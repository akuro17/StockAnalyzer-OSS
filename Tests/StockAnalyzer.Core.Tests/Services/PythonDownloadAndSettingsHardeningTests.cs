using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Services;

public sealed class PythonDownloadAndSettingsHardeningTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa-py-dl-tests", Guid.NewGuid().ToString("N"));

    public PythonDownloadAndSettingsHardeningTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch { /* best-effort cleanup */ }
    }

    [Fact]
    public void PythonSettings_AutoUpdatePackagesOnStartup_DefaultsToFalse()
    {
        var settings = new PythonSettings();
        Assert.False(settings.AutoUpdatePackagesOnStartup);
    }

    [Fact]
    public void StockAnalyzerSettings_PythonAutoUpdatePackagesOnStartup_ReflectsOption()
    {
        IStockAnalyzerSettings CreateSettings(PythonSettings pythonSettings) => new StockAnalyzerSettings(
            new ConfigurationBuilder().Build(),
            Options.Create(pythonSettings),
            Options.Create(new ChartDefaultSettings()),
            Options.Create(new PredictionSettings()),
            Options.Create(new ScreenerSettings()),
            Options.Create(new SmartScreenerSettings()),
            Options.Create(new InfrastructureSettings()),
            Options.Create(new MarketStructureSettings()),
            Options.Create(new PatternRecognitionSettings()),
            Options.Create(new ResilienceSettings()),
            Options.Create(new LocalizationSettings()));

        Assert.False(CreateSettings(new PythonSettings()).PythonAutoUpdatePackagesOnStartup);
        Assert.True(CreateSettings(new PythonSettings { AutoUpdatePackagesOnStartup = true }).PythonAutoUpdatePackagesOnStartup);
    }

    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    [InlineData(false, false, false, false)]
    public void ShouldSkipUpdateCheck_SkipsOnlyWhenInstalledWithoutForceOrStartupUpdate(
        bool isInstalled,
        bool forceUpgrade,
        bool autoUpdateOnStartup,
        bool expectedSkip)
    {
        Assert.Equal(expectedSkip, PythonService.ShouldSkipUpdateCheck(isInstalled, forceUpgrade, autoUpdateOnStartup));
    }

    [Fact]
    public async Task DownloadWithClientAsync_ContentLengthExceedingMax_ThrowsAndDoesNotCreateFile()
    {
        using var handler = new StubHttpHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[1024])
            };
            resp.Content.Headers.ContentLength = 1024;
            return resp;
        });
        using var client = new HttpClient(handler);
        var target = Path.Combine(_root, "too_big.zip");

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PythonEmbeddedInstaller.DownloadWithClientAsync(client, "https://example.invalid/a.zip", target, maxBytes: 512, backoffProvider: null, CancellationToken.None));

        Assert.False(File.Exists(target));
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task DownloadWithClientAsync_StreamExceedingMaxWithoutContentLength_ThrowsAndDeletesPartialFile()
    {
        using var handler = new StubHttpHandler(_ =>
        {
            var stream = new NoLengthStream(new byte[2048]);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(stream)
            };
        });
        using var client = new HttpClient(handler);
        var target = Path.Combine(_root, "stream_overflow.zip");

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PythonEmbeddedInstaller.DownloadWithClientAsync(client, "https://example.invalid/b.zip", target, maxBytes: 1024, backoffProvider: null, CancellationToken.None));

        Assert.False(File.Exists(target));
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task DownloadWithClientAsync_TransientFailure_RetriesAndSucceeds()
    {
        int calls = 0;
        byte[] payload = new byte[] { 1, 2, 3, 4 };
        using var handler = new StubHttpHandler(_ =>
        {
            calls++;
            if (calls < 3)
            {
                throw new HttpRequestException("transient network error");
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
        });
        using var client = new HttpClient(handler);
        var target = Path.Combine(_root, "retry_ok.zip");

        await PythonEmbeddedInstaller.DownloadWithClientAsync(
            client,
            "https://example.invalid/c.zip",
            target,
            maxBytes: 1024,
            backoffProvider: _ => TimeSpan.Zero,
            CancellationToken.None);

        Assert.Equal(3, calls);
        Assert.Equal(payload, await File.ReadAllBytesAsync(target));
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(responder(request));
        }
    }

    private sealed class NoLengthStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;
    }

    [Fact]
    public void PythonInterpreterLocator_TryResolveExecutable_NeverReturnsBareCommandName()
    {
        bool resolved = PythonInterpreterLocator.TryResolveExecutable(out var path);
        if (resolved)
        {
            Assert.True(Path.IsPathFullyQualified(path));
            Assert.True(File.Exists(path));
        }
        else
        {
            Assert.Equal(string.Empty, path);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void PythonScriptLocator_TryResolvePythonRoot_NullOrBlankBase_ReturnsFalseWithoutThrowing(string? baseDir)
    {
        bool resolved = PythonScriptLocator.TryResolvePythonRoot(baseDir, out var root);

        Assert.False(resolved);
        Assert.Equal(string.Empty, root);
    }

    [Fact]
    public void PythonScriptLocator_TryResolvePythonRoot_WalksAncestorsToStockAnalyzerPythonFolder()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), $"pyroot_{Guid.NewGuid():N}");
        string pythonDir = Path.Combine(tempRoot, PythonScriptLocator.PythonRootFolderName);
        string nestedBase = Path.Combine(tempRoot, "bin", "Release", "net8.0");
        string isolatedBase = Path.Combine(Path.GetTempPath(), $"no_pyroot_{Guid.NewGuid():N}", "nested");
        Directory.CreateDirectory(pythonDir);
        Directory.CreateDirectory(nestedBase);
        Directory.CreateDirectory(isolatedBase);

        try
        {
            Assert.True(PythonScriptLocator.TryResolvePythonRoot(nestedBase, out var found));
            Assert.Equal(Path.GetFullPath(pythonDir), Path.GetFullPath(found));

            Assert.False(PythonScriptLocator.TryResolvePythonRoot(isolatedBase, out var missing));
            Assert.Equal(string.Empty, missing);
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
            string isolatedParent = Directory.GetParent(isolatedBase)!.FullName;
            if (Directory.Exists(isolatedParent)) Directory.Delete(isolatedParent, recursive: true);
        }
    }

    [Fact]
    public void PythonInterpreterLocator_NonWindowsPriority_FollowsFourStepOrder()
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), $"venv_prio_{Guid.NewGuid():N}"));
        string embedded = Path.Combine(root, "embedded", "python3");
        string venvPy3 = Path.Combine(root, "venv", "bin", "python3");
        string venvPy = Path.Combine(root, "venv", "bin", "python");
        string bundledRoot = Path.Combine(root, "StockAnalyzer.Python");
        string bundledPy = Path.Combine(bundledRoot, ".venv", "bin", "python");
        string bundledPy3 = Path.Combine(bundledRoot, ".venv", "bin", "python3");
        string pathPy3 = Path.Combine(root, "usr_bin", "python3");

        string pathEnv = string.Join(Path.PathSeparator, Path.Combine(root, "empty_bin"), Path.Combine(root, "usr_bin"));
        var existing = new HashSet<string>(PathDiscovery.PathComparison == StringComparison.OrdinalIgnoreCase
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal)
        {
            embedded, venvPy3, venvPy, bundledPy, bundledPy3, pathPy3
        };

        // 1. Embedded wins over VIRTUAL_ENV, bundled .venv, and PATH
        Assert.True(PythonInterpreterLocator.TryResolveExecutableCore(
            isWindows: false,
            resolveEmbeddedExecutable: _ => embedded,
            getEnvironmentVariable: k => k == "VIRTUAL_ENV" ? Path.Combine(root, "venv") : pathEnv,
            tryResolveBundledPythonRoot: () => bundledRoot,
            fileExists: existing.Contains,
            out var step1));
        Assert.Equal(embedded, step1);

        // 2. VIRTUAL_ENV wins over bundled .venv and PATH when embedded is absent (bin/python3 before bin/python)
        existing.Remove(embedded);
        Assert.True(PythonInterpreterLocator.TryResolveExecutableCore(
            isWindows: false,
            resolveEmbeddedExecutable: _ => embedded,
            getEnvironmentVariable: k => k == "VIRTUAL_ENV" ? Path.Combine(root, "venv") : pathEnv,
            tryResolveBundledPythonRoot: () => bundledRoot,
            fileExists: existing.Contains,
            out var step2a));
        Assert.Equal(venvPy3, step2a);

        existing.Remove(venvPy3);
        Assert.True(PythonInterpreterLocator.TryResolveExecutableCore(
            isWindows: false,
            resolveEmbeddedExecutable: _ => embedded,
            getEnvironmentVariable: k => k == "VIRTUAL_ENV" ? Path.Combine(root, "venv") : pathEnv,
            tryResolveBundledPythonRoot: () => bundledRoot,
            fileExists: existing.Contains,
            out var step2b));
        Assert.Equal(venvPy, step2b);

        // 3. Bundled StockAnalyzer.Python/.venv wins over PATH when VIRTUAL_ENV misses (bin/python before bin/python3)
        existing.Remove(venvPy);
        Assert.True(PythonInterpreterLocator.TryResolveExecutableCore(
            isWindows: false,
            resolveEmbeddedExecutable: _ => embedded,
            getEnvironmentVariable: k => k == "VIRTUAL_ENV" ? Path.Combine(root, "venv") : pathEnv,
            tryResolveBundledPythonRoot: () => bundledRoot,
            fileExists: existing.Contains,
            out var step3a));
        Assert.Equal(bundledPy, step3a);

        existing.Remove(bundledPy);
        Assert.True(PythonInterpreterLocator.TryResolveExecutableCore(
            isWindows: false,
            resolveEmbeddedExecutable: _ => embedded,
            getEnvironmentVariable: k => k == "VIRTUAL_ENV" ? Path.Combine(root, "venv") : pathEnv,
            tryResolveBundledPythonRoot: () => bundledRoot,
            fileExists: existing.Contains,
            out var step3b));
        Assert.Equal(bundledPy3, step3b);

        // 4. PATH python3 used only when embedded, VIRTUAL_ENV, and bundled .venv all miss
        existing.Remove(bundledPy3);
        Assert.True(PythonInterpreterLocator.TryResolveExecutableCore(
            isWindows: false,
            resolveEmbeddedExecutable: _ => embedded,
            getEnvironmentVariable: k => k == "VIRTUAL_ENV" ? Path.Combine(root, "venv") : pathEnv,
            tryResolveBundledPythonRoot: () => bundledRoot,
            fileExists: existing.Contains,
            out var step4));
        Assert.Equal(pathPy3, step4);
    }

    [Fact]
    public void PythonInterpreterLocator_WindowsAndMalformedEnvVars_RespectStrictContracts()
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), $"win_env_{Guid.NewGuid():N}"));
        string bundledPy = Path.Combine(root, "StockAnalyzer.Python", ".venv", "bin", "python");
        string pathPy3 = Path.Combine(root, "usr_bin", "python3");
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { bundledPy, pathPy3 };

        // Windows never falls back to VIRTUAL_ENV, bundled .venv, or PATH when embedded python.exe is missing.
        Assert.False(PythonInterpreterLocator.TryResolveExecutableCore(
            isWindows: true,
            resolveEmbeddedExecutable: _ => Path.Combine(root, "embedded", "python.exe"),
            getEnvironmentVariable: k => k == "VIRTUAL_ENV" ? root : Path.Combine(root, "usr_bin"),
            tryResolveBundledPythonRoot: () => Path.Combine(root, "StockAnalyzer.Python"),
            fileExists: existing.Contains,
            out var winMissing));
        Assert.Equal(string.Empty, winMissing);

        // Non-Windows skips invalid-char VIRTUAL_ENV / PATH segments cleanly without throwing.
        Assert.True(PythonInterpreterLocator.TryResolveExecutableCore(
            isWindows: false,
            resolveEmbeddedExecutable: _ => throw new InvalidOperationException("embedded probe failed"),
            getEnvironmentVariable: k => k == "VIRTUAL_ENV" ? "bad\0venv" : $"bad\0path{Path.PathSeparator}{Path.Combine(root, "usr_bin")}",
            tryResolveBundledPythonRoot: () => null,
            fileExists: existing.Contains,
            out var recovered));
        Assert.Equal(pathPy3, recovered);
    }
}

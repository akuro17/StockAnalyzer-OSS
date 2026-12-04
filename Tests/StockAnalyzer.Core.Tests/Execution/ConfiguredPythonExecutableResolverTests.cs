#nullable enable
using System;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Execution;
using StockAnalyzer.Core.Models.Settings;
using Xunit;

namespace StockAnalyzer.Core.Tests.Execution;

/// <summary>The sandboxed training interpreter: the configured one when a path is set, the embedded one only while it is blank.</summary>
public sealed class ConfiguredPythonExecutableResolverTests : IDisposable
{
    private const string EmbeddedPath = "embedded-python";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "sa_python_resolver_" + Guid.NewGuid().ToString("N"));
    private readonly string _interpreter;

    public ConfiguredPythonExecutableResolverTests()
    {
        Directory.CreateDirectory(_directory);
        _interpreter = Path.Combine(_directory, "python.exe");
        File.WriteAllText(_interpreter, string.Empty);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static ConfiguredPythonExecutableResolver Resolver(string? pythonPath, bool embeddedInstalled = true)
        => new(Options.Create(new PythonSettings { PythonPath = pythonPath }), new Embedded(embeddedInstalled));

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData(null, false)]
    public void ABlankSettingUsesTheEmbeddedInterpreter(string? pythonPath, bool embeddedInstalled)
    {
        ConfiguredPythonExecutableResolver resolver = Resolver(pythonPath, embeddedInstalled);

        bool resolved = resolver.TryResolve(out string path);

        Assert.False(resolver.UsesConfiguredPath);
        Assert.Equal(embeddedInstalled, resolved);
        Assert.Equal(embeddedInstalled ? EmbeddedPath : string.Empty, path);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnExistingConfiguredFileIsUsedWhetherOrNotAnEmbeddedOneExists(bool embeddedInstalled)
    {
        ConfiguredPythonExecutableResolver resolver = Resolver(_interpreter, embeddedInstalled);

        Assert.True(resolver.UsesConfiguredPath);
        Assert.True(resolver.TryResolve(out string path));
        Assert.Equal(_interpreter, path);
    }

    [Fact]
    public void ALeadingSpaceIsRefused() => AssertRefused(" " + _interpreter);

    [Fact]
    public void ATrailingSpaceIsRefused() => AssertRefused(_interpreter + " ");

    [Fact]
    public void SurroundingQuotesAreRefused() => AssertRefused("\"" + _interpreter + "\"");

    [Fact]
    public void ARelativePathOrBareNameIsRefused()
    {
        AssertRefused("python");
        AssertRefused(Path.Combine(".", "python.exe"));
        AssertRefused("~/python3");
    }

    [Fact]
    public void ADirectoryOrAMissingFileIsRefused()
    {
        AssertRefused(_directory);
        AssertRefused(Path.Combine(_directory, "missing.exe"));
    }

    [Fact]
    public void TheSandboxCompositionHonoursTheConfiguredPath()
    {
        IPythonExecutableResolver resolver = RegisteredResolver(Options.Create(new PythonSettings { PythonPath = _interpreter }));

        Assert.IsType<ConfiguredPythonExecutableResolver>(resolver);
        Assert.True(resolver.TryResolve(out string path));
        Assert.Equal(_interpreter, path);
    }

    [Fact]
    public void TheSandboxCompositionWithoutPythonOptionsStillBuildsAResolver()
        => Assert.False(RegisteredResolver(null).UsesConfiguredPath);

    /// <summary>What the sandbox composition registers, built by its own factory (this project has no service-provider package).</summary>
    private static IPythonExecutableResolver RegisteredResolver(IOptions<PythonSettings>? options)
    {
        var services = new ServiceCollection();
        services.AddStockAnalyzerSandboxedExecution(new ConfigurationBuilder().Build());
        ServiceDescriptor descriptor = services.Single(d => d.ServiceType == typeof(IPythonExecutableResolver));
        return (IPythonExecutableResolver)descriptor.ImplementationFactory!(new OnlyPythonOptions(options));
    }

    private sealed class OnlyPythonOptions(IOptions<PythonSettings>? options) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(IOptions<PythonSettings>) ? options : null;
    }

    private static void AssertRefused(string pythonPath)
    {
        ConfiguredPythonExecutableResolver resolver = Resolver(pythonPath);

        Assert.False(resolver.TryResolve(out string path));
        Assert.Equal(string.Empty, path);
        Assert.True(resolver.UsesConfiguredPath);
    }

    private sealed class Embedded(bool installed) : IPythonExecutableResolver
    {
        public bool TryResolve(out string executablePath)
        {
            executablePath = installed ? EmbeddedPath : string.Empty;
            return installed;
        }
    }
}

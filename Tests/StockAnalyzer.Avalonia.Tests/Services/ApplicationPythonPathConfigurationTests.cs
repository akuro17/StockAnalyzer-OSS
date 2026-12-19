using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using StockAnalyzer.Core.Execution;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Services;

public sealed class ApplicationPythonPathConfigurationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sa_ir02_config_" + Guid.NewGuid().ToString("N"));
    public ApplicationPythonPathConfigurationTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, true);
    private PythonSettings Bind() => new ConfigurationBuilder().SetBasePath(_root).AddJsonFile("appsettings.json", optional: true, reloadOnChange: false).Build().GetSection("Python").Get<PythonSettings>() ?? new();
    [Fact]
    public async Task RealNet8NullBindingIsEmptyAndPermitsFallback()
    {
        var path = Path.Combine(_root, "appsettings.json"); File.WriteAllText(path, "{}");
        var store = new ApplicationPythonPathSettingsStore(path); await store.SaveAsync(null, store.Read());
        var options = Bind(); Assert.Equal("", options.PythonPath);
        var fallback = new Fallback(); var resolver = new ConfiguredPythonExecutableResolver(Options.Create(options), fallback);
        Assert.False(resolver.UsesConfiguredPath); Assert.True(resolver.TryResolve(out _)); Assert.Equal(1, fallback.Calls);
    }
    [Theory]
    [InlineData("relative")][InlineData("\"quoted\"")][InlineData(" missing ")]
    public void RealBindingRetainsInvalidNonblankAndForbidsFallback(string path)
    {
        File.WriteAllText(Path.Combine(_root, "appsettings.json"), System.Text.Json.JsonSerializer.Serialize(new { Python = new { PythonPath = path } }));
        var fallback = new Fallback(); var resolver = new ConfiguredPythonExecutableResolver(Options.Create(Bind()), fallback);
        Assert.True(resolver.UsesConfiguredPath); Assert.False(resolver.TryResolve(out _)); Assert.Equal(0, fallback.Calls);
    }
    [Theory]
    [InlineData("{\"\":{\"Python\":{\"PythonPath\":\"keep\"}},\"Python\":{\"PythonPath\":\"replace\"}}")]
    [InlineData("{\"\":{\"Python:PythonPath\":\"keep\"}}")]
    [InlineData("{\"\":{\"pYtHon\":{\"PythonPath\":\"keep\"}},\"python:pythonpath\":\"replace\"}")]
    [InlineData("{\"\":{\"Python\":{\"PythonPath\":\"keep\"}},\"Other\":{\"\":{\"k\":1}}}")]
    public async Task StoreMatchesProviderLogicalDepthAndNeverEditsEmptyNamedAncestors(string json)
    {
        var path = Path.Combine(_root, "appsettings.json"); File.WriteAllText(path, json);
        IConfigurationRoot ReadConfig() => new ConfigurationBuilder().SetBasePath(_root).AddJsonFile("appsettings.json", optional: false, reloadOnChange: false).Build();
        var store = new ApplicationPythonPathSettingsStore(path);
        var before = ReadConfig(); using var beforeLifetime = (IDisposable)before;
        Assert.Equal(before["Python:PythonPath"], store.Read().PythonPath);
        Assert.True(before.Providers.Single().TryGet(":Python:PythonPath", out var kept)); Assert.Equal("keep", kept);
        string fixture = Path.Combine(_root, "existing fixture.exe"); File.WriteAllText(fixture, "not executed");
        await store.SaveAsync(fixture, store.Read());
        var after = ReadConfig(); using var afterLifetime = (IDisposable)after;
        Assert.True(after.Providers.Single().TryGet(":Python:PythonPath", out var actual)); Assert.Equal("keep", actual);
        Assert.Equal(fixture, after["Python:PythonPath"]); Assert.Equal(before["Other::k"], after["Other::k"]);
    }
    [Theory]
    [InlineData("""{"Python":{"First":1},"python":{"PythonPath":"old","Last":2},"Other":3}""", "\"old\"", false)]
    [InlineData("""{"Python":{"First":1},"pYtHon":{"Last":2},"Other":3}""", "\"First\":1", true)]
    [InlineData("""{"Python":{},"Python":{"First":1},"python":{"Last":2},"Other":3}""", "\"First\":1", true)]
    public async Task RepeatedPythonSectionsWithDisjointLeavesMatchRealProvider(string json, string anchor, bool insert)
    {
        string file = Path.Combine(_root, "appsettings.json");
        File.WriteAllText(file, json);
        IConfigurationRoot ReadConfig() => new ConfigurationBuilder().SetBasePath(_root).AddJsonFile("appsettings.json", optional: false, reloadOnChange: false).Build();
        var before = ReadConfig();
        using var beforeLifetime = (IDisposable)before;
        string? previous = before["Python:PythonPath"];
        var provider = before.Providers.Single();
        bool hadSectionValue = provider.TryGet("Python", out string? previousSection);
        var store = new ApplicationPythonPathSettingsStore(file);
        Assert.Equal(previous, store.Read().PythonPath);
        string fixture = Path.Combine(_root, "valid fixture.exe");
        File.WriteAllText(fixture, "not executed");

        await store.SaveAsync(fixture, store.Read());

        string scalar = System.Text.Json.JsonSerializer.Serialize(fixture);
        string expected = json.Replace(anchor, insert ? anchor + ",\"PythonPath\":" + scalar : scalar, StringComparison.Ordinal);
        Assert.Equal(expected, File.ReadAllText(file));
        var after = ReadConfig();
        using var afterLifetime = (IDisposable)after;
        Assert.Equal(fixture, after["Python:PythonPath"]);
        Assert.Equal(before["Python:First"], after["Python:First"]);
        Assert.Equal(before["Python:Last"], after["Python:Last"]);
        Assert.Equal(before["Other"], after["Other"]);
        Assert.Equal(hadSectionValue, after.Providers.Single().TryGet("Python", out string? newSection));
        Assert.Equal(previousSection, newSection);
    }

    private sealed class Fallback : IPythonExecutableResolver
    {
        public int Calls;
        public bool TryResolve(out string executablePath) { Calls++; executablePath = "fixture"; return true; }
    }
}

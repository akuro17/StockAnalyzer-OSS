using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Services;
using StockAnalyzer.TestSupport;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Core.Tests.Services;

[Collection("PathDiscovery UIA environment")]
public class IndicatorUserDefaultServiceTests : IDisposable
{
    private readonly IndicatorUserDefaultService _service = new();
    private readonly string _defaultsFilePath;
    private readonly ReadOnlyDataRootFixture? _fixture;
    private readonly ITestOutputHelper _output;

    public IndicatorUserDefaultServiceTests(ITestOutputHelper output)
    {
        _output = output;
        string? root = Environment.GetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable);
        if (Environment.GetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable) != "1")
        {
            _fixture = ReadOnlyDataRootFixture.Create(readOnly: false);
            _fixture.UseAsBaseDirectory();
            root = _fixture.DataRoot;
        }

        try
        {
            const string file = "user_indicator_defaults.json";
            var expected = Path.Combine(Path.GetFullPath(root!), PathDiscovery.IndicatorDefaultsFolderName, file);
            Assert.Equal(expected, PathDiscovery.ResolveIndicatorDefaultsPathWithoutCreating(file));
            _defaultsFilePath = PathDiscovery.ResolveIndicatorDefaultsPath(file);
            Assert.Equal(expected, _defaultsFilePath);
            foreach (var suffix in new[] { "", ".bak", ".tmp" })
                Assert.False(File.Exists(_defaultsFilePath + suffix), "Refusing to overwrite a pre-existing fixture file.");
        }
        catch
        {
            _fixture?.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        try
        {
            _service.Dispose();
            foreach (var suffix in new[] { "", ".bak", ".tmp" })
                File.Delete(_defaultsFilePath + suffix); // Only files created by this test.
        }
        finally { _fixture?.Dispose(); }
    }

    [Fact]
    public async Task LoadUserDefaultsAsync_WhenNoFileExists_ReturnsEmptyDictionary()
    {
        var defaults = await _service.LoadUserDefaultsAsync();
        Assert.NotNull(defaults);
        Assert.Empty(defaults);
    }

    [Fact]
    public async Task SaveUserDefaultAsync_And_LoadUserDefaultsAsync_RoundTripsSuccessfully()
    {
        var smaSettings = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.SMA,
            DisplayName = "SMA(25)",
            Category = CoreIndicatorCategory.Trend,
            IsEnabled = true,
            Color = IndicatorColor.FromArgb(255, 255, 0, 0),
            ParameterObject = new CoreSmaParameter { Period = 25 }
        };

        await _service.SaveUserDefaultAsync(smaSettings);

        var loaded = await _service.LoadUserDefaultsAsync();
        Assert.True(loaded.ContainsKey(IndicatorType.SMA));
        var loadedSma = loaded[IndicatorType.SMA];
        // The long display name is rebuilt from the type and the saved parameters: "<name> (<parameters>)".
        Assert.Equal("Simple Moving Average (25)", loadedSma.DisplayName);
        Assert.Equal("SMA(25)", loadedSma.ShortDisplayName);
        Assert.Equal(IndicatorColor.FromArgb(255, 255, 0, 0), loadedSma.Color);

        var param = Assert.IsType<CoreSmaParameter>(loadedSma.ParameterObject);
        Assert.Equal(25, param.Period);
    }

    [Fact]
    public async Task SaveUserDefaultAsync_NeverStoresATimeframe_AndTheCallersSettingsAreUnchanged()
    {
        var settings = new CoreIndicatorSettings { TypeEnum = IndicatorType.SMA, ParameterObject = new CoreSmaParameter { Period = 25 } };
        settings.Timeframe = IndicatorTimeframe.Weekly;

        await _service.SaveUserDefaultAsync(settings);

        var loaded = (await _service.LoadUserDefaultsAsync())[IndicatorType.SMA];
        Assert.Equal(IndicatorTimeframe.SameAsChart, loaded.Timeframe);
        Assert.DoesNotContain("[W1]", loaded.DisplayName);
        Assert.Equal(25, Assert.IsType<CoreSmaParameter>(loaded.ParameterObject).Period);
        Assert.Equal(IndicatorTimeframe.Weekly, settings.Timeframe); // the clone is forced, not the argument
    }

    [Fact]
    public async Task LoadUserDefaults_FromAFileThatCarriesATimeframe_ReturnsSameAsChart_OnBothLoadPaths()
    {
        var settings = new CoreIndicatorSettings { TypeEnum = IndicatorType.SMA, ParameterObject = new CoreSmaParameter { Period = 25 } };
        await _service.SaveUserDefaultAsync(settings);
        string json = File.ReadAllText(_defaultsFilePath);
        Assert.Contains("\"Timeframe\"", json, StringComparison.OrdinalIgnoreCase); // pins that the property is persisted at all
        File.WriteAllText(_defaultsFilePath, System.Text.RegularExpressions.Regex.Replace(json, "\"Timeframe\"\\s*:\\s*0", "\"Timeframe\": 1", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
        Assert.Contains("\"Timeframe\": 1", File.ReadAllText(_defaultsFilePath)); // the file now carries Weekly

        Assert.Equal(IndicatorTimeframe.SameAsChart, (await _service.LoadUserDefaultsAsync())[IndicatorType.SMA].Timeframe);
        Assert.Equal(IndicatorTimeframe.SameAsChart, _service.LoadUserDefaults()[IndicatorType.SMA].Timeframe);
    }

    [Fact]
    public async Task ResetToSystemDefaultAsync_RemovesSpecificIndicatorType()
    {
        var smaSettings = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.SMA,
            DisplayName = "SMA(30)",
            ParameterObject = new CoreSmaParameter { Period = 30 }
        };
        var emaSettings = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.EMA,
            DisplayName = "EMA(12)",
            ParameterObject = new CoreEmaParameter { Period = 12 }
        };

        await _service.SaveUserDefaultAsync(smaSettings);
        await _service.SaveUserDefaultAsync(emaSettings);

        var loaded = await _service.LoadUserDefaultsAsync();
        Assert.Equal(2, loaded.Count);

        await _service.ResetToSystemDefaultAsync(IndicatorType.SMA);

        var afterReset = await _service.LoadUserDefaultsAsync();
        Assert.False(afterReset.ContainsKey(IndicatorType.SMA));
        Assert.True(afterReset.ContainsKey(IndicatorType.EMA));
    }

    [Fact]
    public async Task ResetAllToSystemDefaultAsync_RemovesAllDefaults()
    {
        var smaSettings = new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.SMA,
            DisplayName = "SMA(50)",
            ParameterObject = new CoreSmaParameter { Period = 50 }
        };
        await _service.SaveUserDefaultAsync(smaSettings);

        await _service.ResetAllToSystemDefaultAsync();

        var loaded = await _service.LoadUserDefaultsAsync();
        Assert.Empty(loaded);
    }

    // A normal indicator on each side proves that a tagged row cannot publish or overwrite a partial list.
    private static string MixedRows(string middle) => $$"""
        [
          { "TypeEnum": {{(int)IndicatorType.SMA}}, "ParameterObject": { "$type": "CoreSmaParameter", "Period": 27 } },
          {{middle}},
          { "TypeEnum": {{(int)IndicatorType.EMA}}, "ParameterObject": { "$type": "CoreEmaParameter", "Period": 12 } }
        ]
        """;

    private static string Row(int number, string parameter) =>
        $$"""{ "TypeEnum": {{number}}, "ParameterObject": { "$type": "Core{{parameter}}Parameter" } }""";

    [Theory]
    [InlineData(322, "CupHandle", "Rectangle", false)]
    [InlineData(323, "FailedSwingZone", "RisingWedge", true)]
    [InlineData(324, "DailyAmd", "FallingWedge", true)]
    public async Task TaggedConflictRefusesReadsSaveAndSingleResetWithoutChangingFiles(
        int number, string legacy, string current, bool existingTemp)
    {
        File.WriteAllText(_defaultsFilePath, MixedRows(Row(number, legacy)));
        var original = File.ReadAllBytes(_defaultsFilePath);
        byte[] backup = "synthetic-backup"u8.ToArray(), temp = "synthetic-temp"u8.ToArray();
        File.WriteAllBytes(_defaultsFilePath + ".bak", backup);
        if (existingTemp) File.WriteAllBytes(_defaultsFilePath + ".tmp", temp);
        var other = new CoreIndicatorSettings { TypeEnum = IndicatorType.RSI };

        var syncRead = Record.Exception(() => { _service.LoadUserDefaults(); });
        var asyncRead = await Record.ExceptionAsync(() => _service.LoadUserDefaultsAsync());
        var reset = await Record.ExceptionAsync(() => _service.ResetToSystemDefaultAsync(IndicatorType.EMA));
        var beforeSave = File.ReadAllBytes(_defaultsFilePath);
        var save = await Record.ExceptionAsync(() => _service.SaveUserDefaultAsync(other));
        var afterSave = File.ReadAllBytes(_defaultsFilePath);
        _output.WriteLine($"Legacy {number}/{legacy}; SHA256 original={Hash(original)} afterReset={Hash(beforeSave)} afterSave={Hash(afterSave)}; backup={Hash(File.ReadAllBytes(_defaultsFilePath + ".bak"))}; tmp={File.Exists(_defaultsFilePath + ".tmp")}.");

        Assert.Equal(original, beforeSave);
        Assert.Equal(original, afterSave);
        Assert.Equal(backup, File.ReadAllBytes(_defaultsFilePath + ".bak"));
        Assert.Equal(existingTemp, File.Exists(_defaultsFilePath + ".tmp"));
        if (existingTemp) Assert.Equal(temp, File.ReadAllBytes(_defaultsFilePath + ".tmp"));
        foreach (var error in new[] { syncRead, asyncRead, reset, save })
        {
            var refusal = Assert.IsType<InvalidOperationException>(error);
            Assert.True(DefaultCoreIndicatorSettings.IsLegacyTypeConflict(refusal));
            Assert.Contains($"legacy {legacy}", refusal.Message);
        }

        // The same instance must accept this file again once its contents are valid.
        File.WriteAllText(_defaultsFilePath, MixedRows(Row(number, current)));
        Assert.Equal(3, _service.LoadUserDefaults().Count);
        await _service.SaveUserDefaultAsync(other);
        var recovered = await _service.LoadUserDefaultsAsync();
        Assert.Equal(4, recovered.Count);
        Assert.True(recovered.ContainsKey((IndicatorType)number));
        Assert.True(recovered.ContainsKey(IndicatorType.RSI));
        Assert.Equal(27, Assert.IsType<CoreSmaParameter>(recovered[IndicatorType.SMA].ParameterObject).Period);
        Assert.Equal(12, Assert.IsType<CoreEmaParameter>(recovered[IndicatorType.EMA].ParameterObject).Period);
    }


    private static CoreIndicatorSettings Setting(IndicatorType type) => new() { TypeEnum = type };

    private string[] RecoveryFiles() => Directory.GetFiles(Path.GetDirectoryName(_defaultsFilePath)!,
        Path.GetFileName(_defaultsFilePath) + ".corrupt.*");

    [Fact]
    public async Task TwoInstancesSerializeTheEntireMutationAndAnAdmittedSaveSurvivesDisposal()
    {
        using var second = new IndicatorUserDefaultService();
        using var gate = await SerializedPathGate.AcquireAsync(_defaultsFilePath);
        // Both writers reach the same, externally held entry barrier before the last old snapshot is published.
        var firstSave = _service.SaveUserDefaultAsync(Setting(IndicatorType.SMA));
        var secondSave = second.SaveUserDefaultAsync(Setting(IndicatorType.EMA));
        try
        {
            File.WriteAllText(_defaultsFilePath, $$"""[{"TypeEnum":{{(int)IndicatorType.RSI}}}]""");
            _service.Dispose();
        }
        finally { gate.Dispose(); }
        await Task.WhenAll(firstSave, secondSave).WaitAsync(TimeSpan.FromSeconds(10));
        var result = await second.LoadUserDefaultsAsync();
        Assert.Equal(3, result.Count);
        foreach (var type in new[] { IndicatorType.SMA, IndicatorType.EMA, IndicatorType.RSI })
            Assert.True(result.ContainsKey(type));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => _service.SaveUserDefaultAsync(Setting(IndicatorType.RSI)));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => _service.ResetToSystemDefaultAsync(IndicatorType.RSI));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => _service.ResetAllToSystemDefaultAsync());
        Assert.False(SerializedPathGate.IsTracked(_defaultsFilePath));
    }

    [Theory]
    [InlineData("{")]
    [InlineData(" \r\n ")]
    public async Task MalformedFileIsCopiedExactlyOnlyWhenASaveReplacesIt(string json)
    {
        var original = System.Text.Encoding.UTF8.GetBytes(json);
        byte[] backup = [0, 255, 7];
        File.WriteAllBytes(_defaultsFilePath, original);
        File.WriteAllBytes(_defaultsFilePath + ".bak", backup);
        Assert.Empty(await _service.LoadUserDefaultsAsync());
        Assert.Empty(_service.LoadUserDefaults());
        await _service.ResetToSystemDefaultAsync(IndicatorType.SMA);
        Assert.Empty(RecoveryFiles());
        Assert.Equal(original, File.ReadAllBytes(_defaultsFilePath));
        await _service.SaveUserDefaultAsync(Setting(IndicatorType.SMA));
        var copy = Assert.Single(RecoveryFiles());
        try
        {
            Assert.True(Guid.TryParseExact(copy[(_defaultsFilePath.Length + ".corrupt.".Length)..], "N", out _));
            Assert.Equal(original, File.ReadAllBytes(copy));
            _output.WriteLine($"Original={Hash(original)} Recovery={Hash(File.ReadAllBytes(copy))} Backup={Hash(File.ReadAllBytes(_defaultsFilePath + ".bak"))}");
            Assert.Equal(backup, File.ReadAllBytes(_defaultsFilePath + ".bak"));
            Assert.True(_service.LoadUserDefaults().ContainsKey(IndicatorType.SMA));
        }
        finally { File.Delete(copy); }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[{\"TypeEnum\":\"not numeric\"}]")]
    [InlineData("[null]")]
    public async Task ValidJsonConversionFailureCannotReplaceOrQuarantineTheOriginal(string json)
    {
        var original = System.Text.Encoding.UTF8.GetBytes(json);
        byte[] backup = [0, 244, 9];
        File.WriteAllBytes(_defaultsFilePath, original);
        File.WriteAllBytes(_defaultsFilePath + ".bak", backup);
        Assert.Empty(_service.LoadUserDefaults());
        Assert.Empty(await _service.LoadUserDefaultsAsync());
        Assert.NotNull(await Record.ExceptionAsync(() => _service.SaveUserDefaultAsync(Setting(IndicatorType.SMA))));
        Assert.NotNull(await Record.ExceptionAsync(() => _service.ResetToSystemDefaultAsync(IndicatorType.SMA)));
        Assert.Equal(original, File.ReadAllBytes(_defaultsFilePath));
        Assert.Equal(backup, File.ReadAllBytes(_defaultsFilePath + ".bak"));
        Assert.Empty(RecoveryFiles());
    }

    [WindowsFact]
    public async Task DeniedOpenCommitAndDeleteKeepBothFilesAndReleaseTheLease()
    {
        var original = "[]"u8.ToArray();
        byte[] backup = [11, 255, 0];
        File.WriteAllBytes(_defaultsFilePath, original);
        File.WriteAllBytes(_defaultsFilePath + ".bak", backup);
        using (File.Open(_defaultsFilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Empty(_service.LoadUserDefaults());
            Assert.Empty(await _service.LoadUserDefaultsAsync());
            await Assert.ThrowsAnyAsync<IOException>(() => _service.SaveUserDefaultAsync(Setting(IndicatorType.SMA)));
            await Assert.ThrowsAnyAsync<IOException>(() => _service.ResetToSystemDefaultAsync(IndicatorType.SMA));
        }
        using (File.Open(_defaultsFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            // Windows may return access denied rather than a sharing violation from the replace-to-move fallback.
            var commitError = await Record.ExceptionAsync(() => _service.SaveUserDefaultAsync(Setting(IndicatorType.EMA)));
            Assert.True(commitError is IOException or UnauthorizedAccessException, commitError?.ToString());
            await Assert.ThrowsAnyAsync<IOException>(() => _service.ResetAllToSystemDefaultAsync());
        }
        Assert.Equal(original, File.ReadAllBytes(_defaultsFilePath));
        Assert.Equal(backup, File.ReadAllBytes(_defaultsFilePath + ".bak"));
        Assert.Empty(RecoveryFiles());
        Assert.False(SerializedPathGate.IsTracked(_defaultsFilePath));
        await _service.SaveUserDefaultAsync(Setting(IndicatorType.SMA));
        Assert.True(_service.LoadUserDefaults().ContainsKey(IndicatorType.SMA));
    }

    [WindowsFact]
    public async Task FailedQuarantineLeavesMalformedOriginalAndBackupUntouched()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var isolated = ReadOnlyDataRootFixture.Create(readOnly: false);
        using var scope = isolated.UseAsBaseDirectory();
        const string name = "user_indicator_defaults.json";
        var file = PathDiscovery.ResolveIndicatorDefaultsPath(name);
        Assert.Equal(Path.Combine(isolated.DataRoot, PathDiscovery.IndicatorDefaultsFolderName, name), file);
        var original = "{bad"u8.ToArray();
        byte[] backup = [2, 233];
        File.WriteAllBytes(file, original);
        File.WriteAllBytes(file + ".bak", backup);
        var dir = new DirectoryInfo(Path.GetDirectoryName(file)!);
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var previous = dir.GetAccessControl();
        var denied = dir.GetAccessControl();
        denied.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(identity.User!,
            System.Security.AccessControl.FileSystemRights.CreateFiles, System.Security.AccessControl.AccessControlType.Deny));
        dir.SetAccessControl(denied);
        try
        {
            await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => _service.SaveUserDefaultAsync(Setting(IndicatorType.SMA)));
            Assert.Equal(original, File.ReadAllBytes(file));
            Assert.Equal(backup, File.ReadAllBytes(file + ".bak"));
            Assert.Empty(dir.GetFiles(name + ".corrupt.*"));
            _output.WriteLine($"Denied quarantine: Original={Hash(File.ReadAllBytes(file))} Backup={Hash(File.ReadAllBytes(file + ".bak"))}");
        }
        finally { dir.SetAccessControl(previous); }
        Assert.False(SerializedPathGate.IsTracked(file));
    }


    [Fact]
    public async Task ReadersSeePriorSnapshotWhileResetAllWaitsAndDeletionKeepsBackup()
    {
        await _service.SaveUserDefaultAsync(Setting(IndicatorType.SMA));
        byte[] backup = [0, 33, 255];
        File.WriteAllBytes(_defaultsFilePath + ".bak", backup);
        using var gate = await SerializedPathGate.AcquireAsync(_defaultsFilePath);
        var reset = _service.ResetAllToSystemDefaultAsync();
        try
        {
            Assert.False(reset.IsCompleted);
            var asyncRead = await _service.LoadUserDefaultsAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(asyncRead.ContainsKey(IndicatorType.SMA));
            var syncRead = await Task.Run(_service.LoadUserDefaults).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(syncRead.ContainsKey(IndicatorType.SMA));
        }
        finally { gate.Dispose(); }
        await reset.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(File.Exists(_defaultsFilePath));
        Assert.Equal(backup, File.ReadAllBytes(_defaultsFilePath + ".bak"));
    }

    [Fact]
    public async Task UnknownAndMissingTypesAreNoOpsAndNullSettingsAreRejected()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => _service.SaveUserDefaultAsync(null!));
        await _service.SaveUserDefaultAsync(new CoreIndicatorSettings());
        await _service.SaveUserDefaultAsync(Setting((IndicatorType)int.MaxValue));
        Assert.False(File.Exists(_defaultsFilePath));
        Assert.Empty(RecoveryFiles());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TaggedConflictReadLogsTheExactRethrownErrorWithoutChangingFiles(bool asynchronous)
    {
        var original = System.Text.Encoding.UTF8.GetBytes(MixedRows(Row(322, "CupHandle")));
        byte[] backup = [2, 244, 9];
        File.WriteAllBytes(_defaultsFilePath, original);
        File.WriteAllBytes(_defaultsFilePath + ".bak", backup);
        var logger = new ConflictLogger();
        using var service = new IndicatorUserDefaultService(logger);

        var refusal = asynchronous
            ? await Assert.ThrowsAsync<InvalidOperationException>(() => service.LoadUserDefaultsAsync())
            : Assert.Throws<InvalidOperationException>(() => service.LoadUserDefaults());

        Assert.True(DefaultCoreIndicatorSettings.IsLegacyTypeConflict(refusal));
        var log = Assert.Single(logger.Entries);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Error, log.Level);
        Assert.Same(refusal, log.Error);
        Assert.Contains("Failed to load indicator user defaults", log.Message);
        Assert.DoesNotContain(System.Text.Encoding.UTF8.GetString(original), log.Message);
        Assert.Equal(original, File.ReadAllBytes(_defaultsFilePath));
        Assert.Equal(backup, File.ReadAllBytes(_defaultsFilePath + ".bak"));
        Assert.Empty(RecoveryFiles());
    }

    private sealed class ConflictLogger : Microsoft.Extensions.Logging.ILogger<IndicatorUserDefaultService>
    {
        public System.Collections.Generic.List<(Microsoft.Extensions.Logging.LogLevel Level, Exception? Error, string Message)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel level) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel level, Microsoft.Extensions.Logging.EventId eventId,
            TState state, Exception? error, Func<TState, Exception?, string> formatter)
        {
            Entries.Add((level, error, formatter(state, error)));
        }
    }


    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    [Theory]
    [InlineData(322, 329, "CupHandle")]
    [InlineData(323, 330, "FailedSwingZone")]
    [InlineData(324, 331, "DailyAmd")]
    public async Task NumberWithoutParameterAndCurrentTypedIndicatorAreNotConflicts(int number, int current, string name)
    {
        File.WriteAllText(_defaultsFilePath, $$"""[ { "TypeEnum": {{number}} }, {{Row(current, name)}} ]""");
        var loaded = await _service.LoadUserDefaultsAsync();
        Assert.Equal(2, loaded.Count);
        Assert.True(loaded.ContainsKey((IndicatorType)number));
        Assert.True(_service.LoadUserDefaults().ContainsKey((IndicatorType)current));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("null")]
    public async Task UntaggedUnreadableOrEmptyFileStillAllowsNormalSave(string json)
    {
        File.WriteAllText(_defaultsFilePath, json);
        Assert.Empty(await _service.LoadUserDefaultsAsync());
        Assert.Empty(_service.LoadUserDefaults());
        await _service.SaveUserDefaultAsync(new CoreIndicatorSettings { TypeEnum = IndicatorType.SMA });
        Assert.True(_service.LoadUserDefaults().ContainsKey(IndicatorType.SMA));
    }

    [Fact]
    public async Task ExplicitResetAllStillRemovesTaggedFileAndKeepsExistingBackup()
    {
        File.WriteAllText(_defaultsFilePath, MixedRows(Row(322, "CupHandle")));
        File.WriteAllText(_defaultsFilePath + ".bak", "synthetic-backup");
        await _service.ResetAllToSystemDefaultAsync();
        Assert.False(File.Exists(_defaultsFilePath));
        Assert.Equal("synthetic-backup", File.ReadAllText(_defaultsFilePath + ".bak"));
    }
}

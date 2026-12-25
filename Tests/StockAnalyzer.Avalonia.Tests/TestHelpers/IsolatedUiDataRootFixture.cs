using System;
using System.IO;
using StockAnalyzer.Core.Common;
using StockAnalyzer.TestSupport;

namespace StockAnalyzer.Avalonia.Tests.TestHelpers;

/// <summary>
/// Ensures <see cref="PathDiscovery.UiTestEnabledEnvironmentVariable"/> and
/// <see cref="PathDiscovery.UiTestDataRootEnvironmentVariable"/> point to an isolated temporary root
/// when a drawing test class runs outside an external UIA runner, restoring them on disposal.
/// Must be used within <c>[Collection("ReadOnlyDataRoot")]</c> so process-wide path resolution tests never overlap.
/// </summary>
public sealed class IsolatedUiDataRootFixture : IDisposable
{
    private readonly string? _previousEnabled;
    private readonly string? _previousRoot;
    private readonly string? _createdRoot;

    public IsolatedUiDataRootFixture()
    {
        _previousEnabled = Environment.GetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable);
        _previousRoot = Environment.GetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable);

        if (string.Equals(_previousEnabled, "1", StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(_previousRoot))
        {
            return;
        }

        _createdRoot = TestDataIsolationBootstrap.NewTempDirectory("UiDrawingDataRoot");
        Directory.CreateDirectory(_createdRoot);
        Directory.CreateDirectory(Path.Combine(_createdRoot, "Drawings"));
        Environment.SetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable, _createdRoot);
        Environment.SetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable, "1");
    }

    public void Dispose()
    {
        if (_createdRoot is null)
        {
            return;
        }

        Environment.SetEnvironmentVariable(PathDiscovery.UiTestEnabledEnvironmentVariable, _previousEnabled);
        Environment.SetEnvironmentVariable(PathDiscovery.UiTestDataRootEnvironmentVariable, _previousRoot);
        try
        {
            if (Directory.Exists(_createdRoot))
            {
                Directory.Delete(_createdRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of temp test directory
        }
    }
}

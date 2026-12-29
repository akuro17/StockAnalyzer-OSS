#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace StockAnalyzer.TestSupport;

/// <summary>
/// Single source of truth for prerequisite checks in tests: external CLI tools, private repository assets (<c>.agent</c>),
/// and host OS capabilities. Distinguishes genuine absence (explicit skip unless the matching strict env var is <c>"1"</c>)
/// from filesystem obstructions, I/O errors, and permission errors (always fail closed).
/// </summary>
internal static class TestPrerequisites
{
    internal const string DynamicSkipPrefix = "$XunitDynamicSkip$";
    internal const string RequireExternalToolsEnvVar = "SA_REQUIRE_EXTERNAL_TOOLS";
    internal const string RequirePrivateAssetsEnvVar = "SA_REQUIRE_PRIVATE_ASSETS";
    internal const string RequireHostCapabilitiesEnvVar = "SA_REQUIRE_HOST_CAPABILITIES";

    internal static string EnsurePrivateRepositoryFileOrSkip(params string[] relativePathSegments)
        => EnsurePrivateRepositoryFileOrSkip(relativePathSegments, getEnvironmentVariable: null, findRepositoryRoot: null, getAttributes: null);

    internal static string EnsurePrivateRepositoryFileOrSkip(
        IReadOnlyList<string> relativePathSegments,
        Func<string, string?>? getEnvironmentVariable,
        Func<string>? findRepositoryRoot,
        Func<string, FileAttributes>? getAttributes)
    {
        if (relativePathSegments is null || relativePathSegments.Count == 0)
        {
            throw new ArgumentException("At least one relative path segment is required.", nameof(relativePathSegments));
        }

        string[] segments = new string[relativePathSegments.Count];
        for (int i = 0; i < relativePathSegments.Count; i++)
        {
            string segment = relativePathSegments[i];
            if (string.IsNullOrWhiteSpace(segment))
            {
                throw new ArgumentException("Relative path segments cannot be null or whitespace.", nameof(relativePathSegments));
            }

            if (Path.IsPathRooted(segment)
                || segment.Contains("..", StringComparison.Ordinal)
                || segment.IndexOfAny(new[] { '/', '\\' }) >= 0)
            {
                throw new ArgumentException($"Relative path segment '{segment}' must be a single relative component.", nameof(relativePathSegments));
            }

            segments[i] = segment;
        }

        string root = (findRepositoryRoot ?? TestRepositoryRoot.Find)();
        string fullPath = Path.Combine(new[] { root }.Concat(segments).ToArray());
        Func<string, FileAttributes> probe = getAttributes ?? File.GetAttributes;

        if (!IsGenuinelyAbsent(fullPath, probe))
        {
            return fullPath;
        }

        string relativePath = string.Join('/', segments);
        Func<string, string?> readEnv = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        if (string.Equals(readEnv(RequirePrivateAssetsEnvVar), "1", StringComparison.Ordinal))
        {
            throw new XunitException($"Private repository asset required by {RequirePrivateAssetsEnvVar}=1 is absent: {relativePath}");
        }

        throw SkipException.ForSkip($"Private repository asset not present ({relativePath}); check not executed.");
    }

    internal static string EnsureExecutableOnPathOrSkip(string executableBaseName, string toolLabel)
        => EnsureExecutableOnPathOrSkip(executableBaseName, toolLabel, getEnvironmentVariable: null, fileExists: null, isWindows: null);

    internal static string EnsureExecutableOnPathOrSkip(
        string executableBaseName,
        string toolLabel,
        Func<string, string?>? getEnvironmentVariable,
        Func<string, bool>? fileExists,
        bool? isWindows = null)
    {
        if (string.IsNullOrWhiteSpace(executableBaseName))
        {
            throw new ArgumentException("Executable base name is required.", nameof(executableBaseName));
        }

        if (string.IsNullOrWhiteSpace(toolLabel))
        {
            throw new ArgumentException("Tool label is required.", nameof(toolLabel));
        }

        bool win = isWindows ?? OperatingSystem.IsWindows();
        string executableName = win && !executableBaseName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? executableBaseName + ".exe"
            : executableBaseName;

        Func<string, string?> readEnv = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        Func<string, bool> exists = fileExists ?? File.Exists;
        char[] invalidPathChars = Path.GetInvalidPathChars();

        string pathValue = readEnv("PATH") ?? string.Empty;
        foreach (string rawDirectory in pathValue.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string directory = rawDirectory.Trim().Trim('"');
            if (directory.Length == 0 || directory.IndexOfAny(invalidPathChars) >= 0)
            {
                continue;
            }

            string candidate = Path.Combine(directory, executableName);
            if (exists(candidate))
            {
                return candidate;
            }
        }

        if (string.Equals(readEnv(RequireExternalToolsEnvVar), "1", StringComparison.Ordinal))
        {
            throw new XunitException($"External tool '{toolLabel}' ({executableName}) required by {RequireExternalToolsEnvVar}=1 was not found on PATH.");
        }

        throw SkipException.ForSkip($"{toolLabel} ({executableName}) not found on PATH; external check not executed.");
    }

    internal static void SkipHostCapability(string reason, Func<string, string?>? getEnvironmentVariable = null)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("Skip reason is required.", nameof(reason));
        }

        Func<string, string?> readEnv = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        if (string.Equals(readEnv(RequireHostCapabilitiesEnvVar), "1", StringComparison.Ordinal))
        {
            throw new XunitException($"Host capability required by {RequireHostCapabilitiesEnvVar}=1 is unavailable: {reason}");
        }

        throw SkipException.ForSkip(reason);
    }

    private static bool IsGenuinelyAbsent(string path, Func<string, FileAttributes> getAttributes)
    {
        try
        {
            _ = getAttributes(path);
            return false;
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return HasDirectoryAncestorWithoutObstruction(Path.GetDirectoryName(path), getAttributes);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool HasDirectoryAncestorWithoutObstruction(string? parent, Func<string, FileAttributes> getAttributes)
    {
        while (parent is not null)
        {
            try
            {
                return (getAttributes(parent) & FileAttributes.Directory) != 0;
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }

            parent = Path.GetDirectoryName(parent);
        }

        return false;
    }

    internal static bool TryExtractDynamicSkipReason(ITestFailed failed, out string reason)
    {
        string[]? messages = failed.Messages;
        if (messages is not null)
        {
            foreach (string msg in messages)
            {
                if (!string.IsNullOrEmpty(msg) && msg.StartsWith(DynamicSkipPrefix, StringComparison.Ordinal))
                {
                    reason = msg[DynamicSkipPrefix.Length..];
                    return true;
                }
            }
        }

        string[]? exceptionTypes = failed.ExceptionTypes;
        if (exceptionTypes is not null && exceptionTypes.Any(t => string.Equals(t, typeof(SkipException).FullName, StringComparison.Ordinal)))
        {
            reason = messages is { Length: > 0 } ? messages[0] : "Skipped dynamically.";
            return true;
        }

        reason = string.Empty;
        return false;
    }

    internal static async System.Threading.Tasks.Task<RunSummary> RunWithDynamicSkipAsync(
        IMessageBus messageBus,
        Func<IMessageBus, System.Threading.Tasks.Task<RunSummary>> invokeBase)
    {
        var skipBus = new DynamicSkipMessageBus(messageBus);
        RunSummary summary = await invokeBase(skipBus).ConfigureAwait(false);
        if (skipBus.InterceptedSkipCount > 0)
        {
            summary.Failed = Math.Max(0, summary.Failed - skipBus.InterceptedSkipCount);
            summary.Skipped += skipBus.InterceptedSkipCount;
        }

        return summary;
    }
}

internal sealed class DynamicSkipMessageBus : IMessageBus
{
    private readonly IMessageBus _inner;

    internal DynamicSkipMessageBus(IMessageBus inner)
    {
        _inner = inner;
    }

    internal int InterceptedSkipCount { get; private set; }

    public void Dispose() => _inner.Dispose();

    public bool QueueMessage(IMessageSinkMessage message)
    {
        if (message is ITestFailed failed && TestPrerequisites.TryExtractDynamicSkipReason(failed, out string reason))
        {
            InterceptedSkipCount++;
            return _inner.QueueMessage(new TestSkipped(failed.Test, reason));
        }

        return _inner.QueueMessage(message);
    }
}

public sealed class DynamicSkipTestCase : XunitTestCase
{
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete("Called by the de-serializer", error: true)]
    public DynamicSkipTestCase() { }

    public DynamicSkipTestCase(
        IMessageSink diagnosticMessageSink,
        TestMethodDisplay defaultMethodDisplay,
        TestMethodDisplayOptions defaultMethodDisplayOptions,
        ITestMethod testMethod,
        object?[]? testMethodArguments = null)
        : base(diagnosticMessageSink, defaultMethodDisplay, defaultMethodDisplayOptions, testMethod, testMethodArguments)
    {
    }

    public override System.Threading.Tasks.Task<RunSummary> RunAsync(
        IMessageSink diagnosticMessageSink,
        IMessageBus messageBus,
        object?[] constructorArguments,
        ExceptionAggregator aggregator,
        System.Threading.CancellationTokenSource cancellationTokenSource)
        => TestPrerequisites.RunWithDynamicSkipAsync(
            messageBus,
            skipBus => base.RunAsync(diagnosticMessageSink, skipBus, constructorArguments, aggregator, cancellationTokenSource));
}

public sealed class DynamicSkipTheoryTestCase : XunitTheoryTestCase
{
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete("Called by the de-serializer", error: true)]
    public DynamicSkipTheoryTestCase() { }

    public DynamicSkipTheoryTestCase(
        IMessageSink diagnosticMessageSink,
        TestMethodDisplay defaultMethodDisplay,
        TestMethodDisplayOptions defaultMethodDisplayOptions,
        ITestMethod testMethod)
        : base(diagnosticMessageSink, defaultMethodDisplay, defaultMethodDisplayOptions, testMethod)
    {
    }

    public override System.Threading.Tasks.Task<RunSummary> RunAsync(
        IMessageSink diagnosticMessageSink,
        IMessageBus messageBus,
        object?[] constructorArguments,
        ExceptionAggregator aggregator,
        System.Threading.CancellationTokenSource cancellationTokenSource)
        => TestPrerequisites.RunWithDynamicSkipAsync(
            messageBus,
            skipBus => base.RunAsync(diagnosticMessageSink, skipBus, constructorArguments, aggregator, cancellationTokenSource));
}

public sealed class PrerequisiteFactDiscoverer : FactDiscoverer
{
    public PrerequisiteFactDiscoverer(IMessageSink diagnosticMessageSink)
        : base(diagnosticMessageSink)
    {
    }

    protected override IXunitTestCase CreateTestCase(
        ITestFrameworkDiscoveryOptions discoveryOptions,
        ITestMethod testMethod,
        IAttributeInfo factAttribute)
        => new DynamicSkipTestCase(
            DiagnosticMessageSink,
            discoveryOptions.MethodDisplayOrDefault(),
            discoveryOptions.MethodDisplayOptionsOrDefault(),
            testMethod);
}

public sealed class PrerequisiteTheoryDiscoverer : TheoryDiscoverer
{
    public PrerequisiteTheoryDiscoverer(IMessageSink diagnosticMessageSink)
        : base(diagnosticMessageSink)
    {
    }

    protected override IEnumerable<IXunitTestCase> CreateTestCasesForDataRow(
        ITestFrameworkDiscoveryOptions discoveryOptions,
        ITestMethod testMethod,
        IAttributeInfo theoryAttribute,
        object?[] dataRow)
        => new IXunitTestCase[]
        {
            new DynamicSkipTestCase(
                DiagnosticMessageSink,
                discoveryOptions.MethodDisplayOrDefault(),
                discoveryOptions.MethodDisplayOptionsOrDefault(),
                testMethod,
                dataRow)
        };

    protected override IEnumerable<IXunitTestCase> CreateTestCasesForTheory(
        ITestFrameworkDiscoveryOptions discoveryOptions,
        ITestMethod testMethod,
        IAttributeInfo theoryAttribute)
        => new IXunitTestCase[]
        {
            new DynamicSkipTheoryTestCase(
                DiagnosticMessageSink,
                discoveryOptions.MethodDisplayOrDefault(),
                discoveryOptions.MethodDisplayOptionsOrDefault(),
                testMethod)
        };
}

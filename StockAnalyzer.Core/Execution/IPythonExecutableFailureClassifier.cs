using System;

namespace StockAnalyzer.Core.Execution;

/// <summary>Optional caller-owned diagnostics at interpreter resolution and native launch only.</summary>
public interface IPythonExecutableFailureClassifier
{
    Exception ResolutionRejected(bool usesConfiguredPath);
    Exception LaunchFailed(string executablePath, Exception cause);
}

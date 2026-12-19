using System;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Execution;

namespace StockAnalyzer.Avalonia.Services;

/// <summary>Used only by the non-Windows GUI supervised-training factory.</summary>
public sealed class GuiSupervisedPythonFailureClassifier : IPythonExecutableFailureClassifier
{
    public Exception ResolutionRejected(bool usesConfiguredPath) => new GuiSupervisedPythonException(
        usesConfiguredPath ? "TrainingWizard_Python_ConfiguredInvalid" : "TrainingWizard_Python_UnsetNotFound");
    public Exception LaunchFailed(string executablePath, Exception cause) =>
        new GuiSupervisedPythonException("TrainingWizard_Python_LaunchFailed", cause);
}

public sealed class GuiSupervisedPythonException(string localizationKey, Exception? inner = null)
    : Exception(localizationKey, inner)
{
    public string LocalizationKey { get; } = localizationKey;
    public string LocalizedMessage => string.Format(LocalizationManager.Instance[LocalizationKey], ExceptionSanitizer.Sanitize(InnerException?.Message));
}

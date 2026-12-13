namespace StockAnalyzer.Core.ReadOnly.SharedData;

public sealed class SharedDataOptions
{
    public const string ConfigSectionKey = "AiIntegration:SharedDataRoot";
    public const string EnvironmentVariableName = "SA_SHARED_DATA_DIR";

    public string? SharedDataRoot { get; init; }

    public string? ResolveRoot(Func<string, string?>? getEnvironmentVariable = null)
    {
        if (!string.IsNullOrWhiteSpace(SharedDataRoot))
        {
            return SharedDataRoot.Trim();
        }

        var envGetter = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        var envValue = envGetter(EnvironmentVariableName);
        return string.IsNullOrWhiteSpace(envValue) ? null : envValue.Trim();
    }
}

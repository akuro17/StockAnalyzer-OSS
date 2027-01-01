namespace StockAnalyzer.Core.Models.Indicators;

/// <summary>Only a defined type absent from the active registry is known to be unavailable.</summary>
internal static class IndicatorAvailability
{
    internal static bool IsUnregistered(CoreIndicatorSettings setting, IIndicatorFactory factory)
    {
        if (setting.TypeEnum is not { } type || !Enum.IsDefined(type)) return false;
        try { return !factory.IsRegistered(type); }
        catch (Exception)
        {
            // This probe takes no cancellation token. Even an OCE from it is not a caller cancellation
            // or proof of deregistration. The pipeline checks its own token separately.
            return false;
        }
    }

    internal static string FailureText(IndicatorType type) => $"Indicator unavailable (unregistered): {type}.";
}


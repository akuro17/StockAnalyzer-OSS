namespace StockAnalyzer.Core.Models.Settings;

public class SmartScreenerSettings
{
    public const string DefaultScreeningDataPath = "Data/Screening/latest_screening_data.json";

    public string ScreeningDataPath { get; set; } = DefaultScreeningDataPath;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ScreeningDataPath))
            throw new System.InvalidOperationException("SmartScreenerSettings: ScreeningDataPath cannot be empty.");
    }
}

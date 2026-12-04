using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Core.Models.StoredPeriod;
using StockAnalyzer.Core.Models.Training;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Services.ReinforcementLearning;

namespace StockAnalyzer.Avalonia.Services;

/// <summary>One finished read of the stored bar counts with the inputs it was made for (the words of the warnings use these, not the inputs of a later edit).</summary>
/// <param name="MaximumSampleCap">The largest sample limit a user value can reach for this job (what "raise the limit" can promise).</param>
/// <param name="TensorLimited">The set tensor limit keeps <paramref name="MaximumSampleCap"/> below what the memory would allow.</param>
public sealed record SufficiencySnapshot(TrainingSufficiencyResult Result, int RequiredBars, int Window, int Horizon, int Splits, int Gap, int SampleCap,
    DateOnly? End, int MaximumSampleCap = TrainingResourceOverrides.LegacyCap, bool TensorLimited = false);

/// <summary>
/// The words of the warnings under the data period of the Training Wizard (<c>TrainingDataSufficiency</c> gives the figures) and of the sample limit
/// shown there and in the training settings (<c>TrainingCapPolicy</c> gives those). It owns the number format and the
/// culture of those texts, so the view model holds no format literal: the culture is <see cref="DisplayFormat.Culture"/> (SA_ARCHITECTURE_RULES, Culture Invariance).
/// </summary>
public static class TrainingSufficiencyDisplay
{
    private const string NumberFormat = "N0";
    private const string GiBFormat = "0.#";
    /// <summary>The label of the tensor limit on the settings page; every text that tells the user to change it names it by this.</summary>
    private const string TensorSettingKey = "Settings_TrainingWizard_MaxTensorSize";

    /// <summary>Which shapes get a raised automatic value (settings page and wizard); every number is the one the policy uses.</summary>
    public static string Eligibility()
        => string.Format(DisplayFormat.Culture, LocalizationManager.Instance["Training_SampleLimit_Eligibility"],
            TrainingMemoryModelLimits.MeasuredChannels, TrainingMemoryModelLimits.MeasuredWindowSize,
            TrainingMemoryModelLimits.MeasuredNetworkArchitecture.ToUpperInvariant(), Number(TrainingResourceOverrides.LegacyCap));

    /// <summary>The help text of the tensor limit.</summary>
    public static string TensorHelp()
        => string.Format(DisplayFormat.Culture, LocalizationManager.Instance["Settings_TrainingWizard_TensorHelp"],
            Number(TrainingResourceOverrides.LegacyCap));

    /// <summary>Settings page: the automatic value of the reference shape, or that the measured ceiling limits it.</summary>
    public static string AutomaticSamples(TrainingCapGuide guide)
    {
        var text = LocalizationManager.Instance;
        return guide.LimitedByMeasuredCeiling
            ? string.Format(DisplayFormat.Culture, text["Settings_TrainingWizard_AutoLimited"], Number(guide.AutomaticCap))
            : string.Format(DisplayFormat.Culture, text["Settings_TrainingWizard_AutoValue"], Number(guide.AutomaticCap),
                TrainingMemoryModelLimits.MeasuredWindowSize, TrainingMemoryModelLimits.MeasuredChannels,
                ((double)guide.BudgetBytes / RlArtifactSettings.BytesPerGiB).ToString(GiBFormat, DisplayFormat.Culture));
    }

    /// <summary>Settings page: how far a user value can go for the reference shape.</summary>
    public static string HardCapGuide(TrainingCapGuide guide)
        => string.Format(DisplayFormat.Culture, LocalizationManager.Instance["Settings_TrainingWizard_HardCapGuide"],
            TrainingMemoryModelLimits.MeasuredWindowSize, TrainingMemoryModelLimits.MeasuredChannels, Number(guide.HardCap));

    /// <summary>Wizard: the sample limit of the current job and the automatic value of its shape.</summary>
    public static string JobSampleLimit(TrainingCapDecision decision)
        => string.Format(DisplayFormat.Culture, LocalizationManager.Instance["TrainingWizard_SampleLimit_Job"], Number(decision.MaxSamples),
            Number(decision.AutomaticCap));

    /// <summary>Wizard: one line per notice of the decision; empty when it has none.</summary>
    public static string JobLimitNotices(TrainingCapDecision decision)
    {
        var text = LocalizationManager.Instance;
        var lines = new List<string>();
        void Add(TrainingCapNotices notice, string key, params object[] values)
        {
            if (decision.Notices.HasFlag(notice)) lines.Add(string.Format(DisplayFormat.Culture, text[key], values));
        }

        Add(TrainingCapNotices.ClampedToHardCap, "TrainingWizard_SampleLimit_Clamped", Number(decision.HardCap));
        string tensorSetting = text[TensorSettingKey];
        Add(TrainingCapNotices.TensorReducedToHardBudget, "TrainingWizard_SampleLimit_TensorReduced", Number(decision.MaxTensorSizeMiB), tensorSetting);
        Add(TrainingCapNotices.ReducedForTensor, "TrainingWizard_SampleLimit_ReducedForTensor", Number(decision.MaxTensorSizeMiB),
            Number(decision.MaxSamples), tensorSetting);
        Add(TrainingCapNotices.SampleFloorAboveTensor, "TrainingWizard_SampleLimit_FloorAboveTensor", Number(decision.MaxTensorSizeMiB),
            Number(decision.MaxSamples), tensorSetting);
        Add(TrainingCapNotices.MayRunOutOfMemory, "TrainingWizard_SampleLimit_MayRunOutOfMemory");
        Add(TrainingCapNotices.UnmeasuredConfiguration, "TrainingWizard_SampleLimit_Unmeasured");
        Add(TrainingCapNotices.BeyondMeasuredRange, "TrainingWizard_SampleLimit_BeyondMeasured",
            Number(TrainingMemoryModelLimits.MeasuredAutoCapCeiling), TrainingResourceOverrides.MaximumRunDurationMinutes);
        Add(TrainingCapNotices.ExceedsProfileBudget, "TrainingWizard_SampleLimit_ExceedsBudget");
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Tickers that have too few bars in the period, with the start that would fix it and the tickers no start can fix; empty when no ticker is short.</summary>
    public static string RequirementWarning(SufficiencySnapshot snapshot)
    {
        var result = snapshot.Result;
        if (result.ShortSymbols.Count == 0) return string.Empty;
        var text = LocalizationManager.Instance;
        string line = string.Format(DisplayFormat.Culture, text["TrainingWizard_Sufficiency_Short"], Number(snapshot.RequiredBars), snapshot.Window, snapshot.Horizon,
            snapshot.Splits, snapshot.Gap, SymbolList(result.ShortSymbols, info => info.BarsInRange));
        if (result.MinimumStart is { } minimumStart)
        {
            string end = snapshot.End is { } endDate ? Date(endDate) : text["TrainingWizard_Sufficiency_LatestBar"];
            line += " " + string.Format(DisplayFormat.Culture, text["TrainingWizard_Sufficiency_StartHint"], Date(minimumStart), Number(snapshot.RequiredBars), end);
        }
        if (result.Unreachable.Count > 0)
            line += " " + string.Format(DisplayFormat.Culture, text["TrainingWizard_Sufficiency_Unreachable"], SymbolList(result.Unreachable, info => info.BarsUpToEnd));
        return line;
    }

    /// <summary>The sample estimate against the cap and what to change; empty when the estimate fits.</summary>
    public static string SampleLimitWarning(SufficiencySnapshot snapshot)
    {
        var result = snapshot.Result;
        if (!result.OverLimit) return string.Empty;
        var text = LocalizationManager.Instance;
        string line = string.Format(DisplayFormat.Culture, text["TrainingWizard_Sufficiency_Limit"], Number(result.TotalEstimate), result.TickerCount, Number(snapshot.SampleCap));
        string tail;
        if (result.MinimumStart is { } minimumStart && result.TotalAtMinimumStart is { } atMinimum && atMinimum <= snapshot.SampleCap)
            tail = string.Format(DisplayFormat.Culture, text["TrainingWizard_Sufficiency_LimitStart"], Date(minimumStart), Number(atMinimum));
        else if (result.MaxTickers == 0)
            tail = snapshot.SampleCap < snapshot.MaximumSampleCap
                ? string.Format(DisplayFormat.Culture, text["TrainingWizard_Sufficiency_LimitSingle"], Number(result.EstimateAtRequiredBars),
                    Number(snapshot.SampleCap), Number(snapshot.MaximumSampleCap))
                : string.Format(DisplayFormat.Culture,
                    text[snapshot.TensorLimited ? "TrainingWizard_Sufficiency_LimitSingleTensor" : "TrainingWizard_Sufficiency_LimitSingleAtMaximum"],
                    Number(result.EstimateAtRequiredBars), Number(snapshot.SampleCap), text[TensorSettingKey]);
        else if (result.MaxTickers is { } maxTickers && maxTickers < result.TickerCount)
            tail = string.Format(DisplayFormat.Culture, text["TrainingWizard_Sufficiency_LimitTickers"], maxTickers, result.TickerCount - maxTickers);
        else
            tail = text["TrainingWizard_Sufficiency_LimitFewer"];
        return line + " " + tail;
    }

    /// <summary>"SYM (n bars), SYM (n bars)" for the first <see cref="TrainingWizardUiLayout.SufficiencyListedSymbolsMax"/> symbols, then "+k more".</summary>
    private static string SymbolList(IReadOnlyList<SymbolBarInfo> infos, Func<SymbolBarInfo, int> bars)
    {
        var text = LocalizationManager.Instance;
        string list = string.Join(", ", infos.Take(TrainingWizardUiLayout.SufficiencyListedSymbolsMax)
            .Select(info => string.Format(DisplayFormat.Culture, text["TrainingWizard_Sufficiency_SymbolBars"], info.Symbol, Number(bars(info)))));
        int more = infos.Count - TrainingWizardUiLayout.SufficiencyListedSymbolsMax;
        return more > 0 ? list + " " + string.Format(DisplayFormat.Culture, text["TrainingWizard_Sufficiency_More"], more) : list;
    }

    private static string Number(long value) => value.ToString(NumberFormat, DisplayFormat.Culture);

    private static string Date(DateOnly date) => DisplayFormat.Date(date.ToDateTime(TimeOnly.MinValue));
}

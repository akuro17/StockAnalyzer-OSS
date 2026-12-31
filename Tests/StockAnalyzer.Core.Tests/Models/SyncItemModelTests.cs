using System;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Services;
using Xunit;

namespace StockAnalyzer.Core.Tests.Models;

public sealed class SyncItemModelTests
{
    private static OhlcQuarantineEntry Entry(
        string symbol,
        int invalidCount,
        string? firstDate,
        params string[] reasons)
        => new(symbol, 1234, 5678, invalidCount, 0, firstDate, reasons, DateTimeOffset.UnixEpoch);

    [Fact]
    public void MarkError_SanitizesPathsExtractsModuleNotFoundAndBoundsSummaryAndTooltip()
    {
        var model = new SyncItemModel("AAPL", "D1");
        string longLog = new string('x', 900);
        string rawError =
            "Update pipeline failed with exit code 1.\n" +
            "Logs:\n" +
            "[STDERR] File \"/home/alice/stock/update_daily.py\", line 5, in <module>\n" +
            "[STDERR] ModuleNotFoundError: No module named 'polars'\n" +
            longLog;

        model.MarkError(rawError);

        Assert.Equal(SyncStatus.Error, model.Status);
        Assert.Null(model.QuarantinedEntry);
        Assert.NotNull(model.ErrorMessage);
        Assert.DoesNotContain("alice", model.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<USER_DIR>", model.ErrorMessage, StringComparison.Ordinal);

        Assert.NotNull(model.ErrorSummary);
        Assert.True(model.ErrorSummary!.Length <= SyncItemModel.MaxErrorSummaryLength);
        Assert.Contains("ModuleNotFoundError: No module named 'polars'", model.ErrorSummary, StringComparison.Ordinal);
        Assert.Equal(model.ErrorSummary, model.ProgressText);

        Assert.NotNull(model.ErrorTooltip);
        Assert.True(model.ErrorTooltip!.Length <= SyncItemModel.MaxErrorTooltipLength);
        Assert.EndsWith("...", model.ErrorTooltip, StringComparison.Ordinal);
    }

    [Fact]
    public void MarkSyncingAndMarkComplete_ClearErrorFields()
    {
        var model = new SyncItemModel("AAPL", "D1");
        model.MarkError("Pip command failed with exit code 1");

        Assert.NotNull(model.ErrorSummary);
        Assert.NotNull(model.ErrorTooltip);

        model.MarkSyncing();
        Assert.Null(model.ErrorMessage);
        Assert.Null(model.ErrorSummary);
        Assert.Null(model.ErrorTooltip);
        Assert.Null(model.QuarantinedEntry);

        model.MarkError("Another error");
        model.MarkComplete();
        Assert.Null(model.ErrorMessage);
        Assert.Null(model.ErrorSummary);
        Assert.Null(model.ErrorTooltip);
        Assert.Null(model.QuarantinedEntry);
        Assert.Equal("Complete", model.ProgressText);
    }

    [Fact]
    public void MarkError_WhitespaceInput_NormalizesToNonEmptyErrorMessage()
    {
        var model = new SyncItemModel("AAPL", "D1");
        model.MarkError("   ");

        Assert.Equal(SyncStatus.Error, model.Status);
        Assert.Equal("Unknown error", model.ErrorMessage);
        Assert.Equal("Unknown error", model.ErrorSummary);
        Assert.Equal("Unknown error", model.ErrorTooltip);
        Assert.Equal("Unknown error", model.ProgressText);
        Assert.Null(model.QuarantinedEntry);
    }

    [Fact]
    public void MarkError_ConfirmedQuarantine_9531T_PrioritizesCompactRowAndPreservesDiagnosticText()
    {
        var entry = Entry("9531-T", 1, "2022-05-17", "LowAboveClose");
        string fullDiagnostic =
            "Weekly and monthly file generation failed for 1 ticker(s) (9531-T). The daily data were updated. " +
            "QuarantinedInvalidOhlc: Symbol '9531-T' is quarantined due to invalid stored OHLCV bars " +
            "(invalid=1, nonMonotonic=0, first=2022-05-17, reasons=[LowAboveClose]). Re-fetch or replace the daily data before evaluating.";
        Assert.Equal(310, fullDiagnostic.Length);

        var model = new SyncItemModel("9531-T", "D1");
        model.MarkError(fullDiagnostic, entry);

        Assert.Equal(entry, model.QuarantinedEntry);
        Assert.Equal("2022-05-17 | LowAboveClose | 1 | 9531-T", model.ErrorSummary);
        Assert.Equal(model.ErrorSummary, model.ProgressText);
        Assert.Equal(fullDiagnostic, model.ErrorMessage);
        Assert.Equal(fullDiagnostic, model.ErrorTooltip);
    }

    [Fact]
    public void MarkError_ConfirmedQuarantine_4838T_FormatsFiveInvalidBars()
    {
        var entry = Entry("4838-T", 5, "2003-03-27", "HighBelowOpen");
        var model = new SyncItemModel("4838-T", "D1");

        model.MarkError("Weekly and monthly file generation failed for 1 ticker(s) (4838-T).", entry);

        Assert.Equal(entry, model.QuarantinedEntry);
        Assert.Equal("2003-03-27 | HighBelowOpen | 5 | 4838-T", model.ErrorSummary);
    }

    [Fact]
    public void MarkError_ConfirmedQuarantine_4307T_IdentifiesMultipleReasonsAsSymbolWideInContractOrder()
    {
        var entry = Entry("4307-T", 4, "2009-07-31", "HighBelowClose", "LowAboveClose");
        var model = new SyncItemModel("4307-T", "D1");

        model.MarkError("Weekly and monthly file generation failed for 1 ticker(s) (4307-T).", entry);

        Assert.Equal("2009-07-31 | symbol reasons: HighBelowClose, LowAboveClose | 4 | 4307-T", model.ErrorSummary);
    }

    [Fact]
    public void MarkError_ConfirmedQuarantine_LongSymbolAndManyCodes_CompactsReasonsAndBoundsTo180()
    {
        string longSymbol = new string('A', 150) + "-T";
        var entry = Entry(
            longSymbol,
            7,
            "2021-01-04",
            "HighBelowLow",
            "HighBelowOpen",
            "HighBelowClose",
            "LowAboveOpen",
            "LowAboveClose");
        var model = new SyncItemModel(longSymbol, "D1");

        model.MarkError("Weekly and monthly file generation failed.", entry);

        Assert.NotNull(model.ErrorSummary);
        Assert.True(model.ErrorSummary!.Length <= SyncItemModel.MaxErrorSummaryLength);
        Assert.StartsWith("2021-01-04 | symbol reasons: HighBelowLow (+4) | 7 | ", model.ErrorSummary, StringComparison.Ordinal);
        Assert.EndsWith("...", model.ErrorSummary, StringComparison.Ordinal);
    }

    [Fact]
    public void MarkError_ConfirmedQuarantine_UnknownDate_UsesExplicitFallback()
    {
        var entry = Entry("9531-T", 1, null, "LowAboveClose");
        var model = new SyncItemModel("9531-T", "D1");

        model.MarkError("Generation failed", entry);

        Assert.Equal("unknown date | LowAboveClose | 1 | 9531-T", model.ErrorSummary);
    }

    [Fact]
    public void MarkError_MismatchedQuarantineSymbol_IgnoresStructuredEntryAndKeepsLegacySummary()
    {
        var entry = Entry("9531-T", 1, "2022-05-17", "LowAboveClose");
        var model = new SyncItemModel("4307-T", "D1");

        model.MarkError("Plain error detail for 4307-T", entry);

        Assert.Null(model.QuarantinedEntry);
        Assert.Equal("Plain error detail for 4307-T", model.ErrorSummary);
        Assert.Equal(model.ErrorSummary, model.ProgressText);
    }

    [Fact]
    public void MarkError_ImportErrorTakesPrecedenceAndSubsequentTransitionsResetQuarantine()
    {
        var entry = Entry("9531-T", 1, "2022-05-17", "LowAboveClose");
        var model = new SyncItemModel("9531-T", "D1");

        model.MarkError("Update failed\nModuleNotFoundError: No module named 'polars'", entry);
        Assert.Null(model.QuarantinedEntry);
        Assert.Contains("ModuleNotFoundError: No module named 'polars'", model.ErrorSummary, StringComparison.Ordinal);

        model.MarkError("Quarantine failure", entry);
        Assert.NotNull(model.QuarantinedEntry);

        model.MarkError("Generic network timeout");
        Assert.Null(model.QuarantinedEntry);
        Assert.Equal("Generic network timeout", model.ErrorSummary);

        model.MarkError("Quarantine failure", entry);
        model.MarkWaiting();
        Assert.Null(model.QuarantinedEntry);
        Assert.Null(model.ErrorSummary);

        model.MarkError("Quarantine failure", entry);
        model.MarkCanceled();
        Assert.Null(model.QuarantinedEntry);
        Assert.Null(model.ErrorSummary);
    }
}

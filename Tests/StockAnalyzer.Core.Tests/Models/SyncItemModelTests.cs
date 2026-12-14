using System;
using StockAnalyzer.Core.Models;
using Xunit;

namespace StockAnalyzer.Core.Tests.Models;

public sealed class SyncItemModelTests
{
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

        model.MarkError("Another error");
        model.MarkComplete();
        Assert.Null(model.ErrorMessage);
        Assert.Null(model.ErrorSummary);
        Assert.Null(model.ErrorTooltip);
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
    }
}

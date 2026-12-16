#nullable enable
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

public sealed class BulkTagEditViewModelTests
{
    [Fact]
    public void SelectTag_WhenInputIsEmpty_SetsTrimmedTag()
    {
        var vm = new BulkTagEditViewModel(new[] { "AI", "Growth" });

        vm.SelectTagCommand.Execute("  AI  ");

        Assert.Equal("AI", vm.BulkTagInput);
    }

    [Fact]
    public void SelectTag_WithSemicolonSeparatedExistingTags_DeduplicatesCaseInsensitively()
    {
        var vm = new BulkTagEditViewModel(new[] { "AI", "Growth" })
        {
            BulkTagInput = "AI; Growth"
        };

        vm.SelectTagCommand.Execute("ai");

        Assert.Equal("AI; Growth", vm.BulkTagInput);
    }

    [Fact]
    public void SelectTag_WithMixedCommaAndSemicolonDelimiters_AppendsAndNormalizesToCommaSpace()
    {
        var vm = new BulkTagEditViewModel(new[] { "AI", "Growth", "Semiconductor" })
        {
            BulkTagInput = " AI ; Growth , ; "
        };

        vm.SelectTagCommand.Execute("Semiconductor");

        Assert.Equal("AI, Growth, Semiconductor", vm.BulkTagInput);
    }

    [Fact]
    public void SelectTag_WithBlankTag_IsNoOp()
    {
        var vm = new BulkTagEditViewModel(new[] { "AI" })
        {
            BulkTagInput = "AI; Growth"
        };

        vm.SelectTagCommand.Execute("   ");

        Assert.Equal("AI; Growth", vm.BulkTagInput);
    }
}
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using StockAnalyzer.Avalonia.Common;
using StockAnalyzer.Core.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Common;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.ViewModels;

/// <summary>Unit tests of the pure helpers shared by the two indicator registration dialogs.</summary>
public class IndicatorRegistrationCatalogTests
{
    internal static readonly string[] StoredNames =
        ["ADX (14)", "ADX (14)", "ADX (14)", "Custom band", "ADX(14)", "Already (PlusDI)", "Legacy", "Legacy empty", "ADX(14)(PlusDI)", "ADX", "ADX"];
    private static readonly string[] Keys = ["PlusDI", "ADX", "Main", "PlusDI", "PlusDI", "PlusDI", "NotAKey", "", "PlusDI", "ADX", "PlusDI"];
    private static readonly string[] Labels =
        ["ADX (14) (PlusDI)", "ADX (14)", "ADX (14)", "Custom band (PlusDI)", "ADX(14) (PlusDI)", "Already (PlusDI)", "Legacy", "Legacy empty", "ADX(14)(PlusDI)", "ADX", "ADX (PlusDI)"];

    internal static async Task WithRegisteredAdxFixture(Func<string,Task> onOpen)
    {
        string path = Path.Combine(Path.GetTempPath(), $"sa-registered-series-{Guid.NewGuid():N}.json");
        // Records predate display disambiguation. Write them once; open fresh services and VMs for both reads.
        byte[] original = JsonSerializer.SerializeToUtf8Bytes(Keys.Select((key, i) => new
        {
            Id = $"row-{i}", TypeEnum = (int)IndicatorType.ADX, OutputSeriesName = key,
            UseShortName = i == 4, DisplayName = StoredNames[i]
        }));
        try
        {
            await File.WriteAllBytesAsync(path, original);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                await onOpen(path);
                Assert.Equal(original, await File.ReadAllBytesAsync(path));
            }
        }
        finally { File.Delete(path); }
    }

    internal static void CheckRegisteredAdx(IReadOnlyList<CoreIndicatorSettings> rows, bool driver,
        Func<CoreIndicatorSettings,(string Preview,string Selected,CoreIndicatorSettings Editing)> select)
    {
        Assert.Equal(Enumerable.Range(0, Keys.Length).Select(i => $"row-{i}"), rows.Select(r => r.Id));
        var sources = new ObservableCollection<IndicatorReferenceOption>();
        var drivers = new ObservableCollection<IndicatorReferenceOption>();
        IndicatorReferenceHelper.PopulateReferenceOptions(sources, drivers, null, null,
            registeredSourceIndicators: driver ? null : rows, registeredDrivers: driver ? rows : null);
        var menu = (driver ? drivers : sources).Skip(1).ToArray();
        Assert.Equal(rows.Select(r => r.Id), menu.Select(m => m.Id));
        Assert.Equal(Labels, menu.Select(m => m.DisplayName));

        var candles = Enumerable.Range(0, 60).Select(i => new CoreCandleData(
            new DateTime(2024,1,1).AddDays(i), 10m+i, 12m+i, 8m+i, 10m+i, 1000)).ToArray();
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var label = IndicatorReferenceHelper.RegisteredLabelConverter.Convert(
                new object?[] {row,row.DisplayName,row.OutputSeriesName,row.UseShortName,row.ShortDisplayName},
                typeof(string), null, CultureInfo.InvariantCulture);
            Assert.Equal(Labels[i], label);
            var (preview, selected, editing) = select(row);
            Assert.Equal(Labels[i], preview);
            Assert.Equal(row.Id, editing.Id);
            Assert.Equal(StoredNames[i], row.DisplayName);
            Assert.Equal(Keys[i], row.OutputSeriesName);
            if (Keys[i] is "" or "NotAKey") continue; // No inferred series or migration for unidentifiable old records.
            var calc = IndicatorFactory.Default.Create(IndicatorType.ADX)!;
            calc.Configure(editing.ParameterObject!);
            var result = calc.Calculate(candles);
            Assert.True(IndicatorOutputSeriesResolver.TryResolveSeries(result, IndicatorType.ADX, selected, editing.PriceSource, out var chosen));
            var expected = Keys[i] == "PlusDI" ? result.GetSeries("PlusDI") : result.MainValues;
            Assert.Equal(expected.ToArray(), chosen.ToArray());
            Assert.Equal(100m, result.MainValues[^1]);
            Assert.InRange(result.GetSeries("PlusDI")[^1]!.Value, 24m, 25m);
        }
    }

    private static readonly IReadOnlyList<string> NoOutputs = Array.Empty<string>();

    private static CoreIndicatorSettings Sma(int period) => new()
    {
        TypeEnum = IndicatorType.SMA,
        ParameterObject = new CoreSmaParameter { Period = period }
    };

    [Fact]
    public void BuildItems_SkipsPrice_OrdersByShortName_AndMapsMissingDefaultToOther()
    {
        var types = new[] { IndicatorType.SMA, IndicatorType.Price, IndicatorType.MACD, IndicatorType.EMA };
        var defaults = new List<CoreIndicatorSettings>
        {
            new() { TypeEnum = IndicatorType.SMA, Category = CoreIndicatorCategory.Trend },
            new() { TypeEnum = IndicatorType.MACD, Category = CoreIndicatorCategory.Oscillator },
        };

        var items = IndicatorRegistrationCatalog.BuildItems(types, defaults);

        Assert.Equal(new[] { "EMA", "MACD", "SMA" }, items.Select(i => i.ShortName).ToArray());
        Assert.DoesNotContain(items, i => i.Type == IndicatorType.Price);
        Assert.Equal(CoreIndicatorCategory.Other, items.Single(i => i.Type == IndicatorType.EMA).Category);
        Assert.Equal(CoreIndicatorCategory.Oscillator, items.Single(i => i.Type == IndicatorType.MACD).Category);
        Assert.Equal(CoreIndicatorCategory.Trend, items.Single(i => i.Type == IndicatorType.SMA).Category);
        Assert.All(items, i => Assert.Equal(i.Type.GetDescription(), i.DisplayName));
    }

    [Fact]
    public void BuildItems_OrdersByShortNameWithOrdinalComparison_UpperCaseAcronymsBeforePascalCaseNames()
    {
        var types = new[] { IndicatorType.AccelerationOscillator, IndicatorType.ADX, IndicatorType.SMA };

        var items = IndicatorRegistrationCatalog.BuildItems(types, new List<CoreIndicatorSettings>());

        string[] expected = types.Select(t => t.ToString()).ToArray();
        Array.Sort(expected, StringComparer.Ordinal);
        Assert.Equal(expected, items.Select(i => i.ShortName).ToArray());
        Assert.True(items.FindIndex(i => i.ShortName == "ADX") < items.FindIndex(i => i.ShortName == "AccelerationOscillator"));
    }

    [Fact]
    public void BuildItems_NoTypes_ReturnsEmptyList()
    {
        Assert.Empty(IndicatorRegistrationCatalog.BuildItems(Array.Empty<IndicatorType>(), new List<CoreIndicatorSettings>()));
    }

    [Fact]
    public void FormatPreviewName_NullSettings_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, IndicatorRegistrationCatalog.FormatPreviewName(null, false, false, null, NoOutputs));
    }

    [Fact]
    public void FormatPreviewName_PriceSource_UsesLabelOrShortName()
    {
        var price = new CoreIndicatorSettings { TypeEnum = IndicatorType.Price, PriceSource = PriceType.Typical };

        Assert.Equal(PriceDataHelper.FormatPriceTypeLabel(PriceType.Typical), IndicatorRegistrationCatalog.FormatPreviewName(price, false, false, null, NoOutputs));
        Assert.Equal("Typical", IndicatorRegistrationCatalog.FormatPreviewName(price, true, false, null, NoOutputs));
    }

    [Fact]
    public void FormatPreviewName_ParameterisedIndicator_LongKeepsSpaceShortRemovesIt()
    {
        string longName = IndicatorRegistrationCatalog.FormatPreviewName(Sma(20), false, false, null, NoOutputs);
        string shortName = IndicatorRegistrationCatalog.FormatPreviewName(Sma(20), true, false, null, NoOutputs);

        Assert.Equal(new CoreSmaParameter { Period = 20 }.GetDisplayName(IndicatorType.SMA.GetDescription()), longName);
        Assert.Equal("SMA(20)", shortName);
    }

    [Fact]
    public void FormatPreviewName_WithoutParameterObject_UsesTheBaseName()
    {
        var settings = new CoreIndicatorSettings { TypeEnum = IndicatorType.SMA };

        Assert.Equal(IndicatorType.SMA.GetDescription(), IndicatorRegistrationCatalog.FormatPreviewName(settings, false, false, null, NoOutputs));
        Assert.Equal("SMA", IndicatorRegistrationCatalog.FormatPreviewName(settings, true, false, null, NoOutputs));
    }

    [Fact]
    public void FormatPreviewName_NoTypeEnum_UsesUnknown()
    {
        Assert.Equal("Unknown", IndicatorRegistrationCatalog.FormatPreviewName(new CoreIndicatorSettings(), false, false, null, NoOutputs));
    }

    [Theory]
    [InlineData("Signal", true, true)]      // not the first output, not main -> suffix
    [InlineData("MacdLine", true, false)]   // the first output -> no suffix
    [InlineData("Main", true, false)]       // the main series name -> no suffix (value taken from IndicatorResult.MainSeriesName below)
    [InlineData("", true, false)]           // empty selection -> no suffix
    [InlineData("Signal", false, false)]    // indicator has a single output -> no suffix
    public void FormatPreviewName_OutputSuffix_FollowsTheSelectionRules(string selected, bool multiple, bool expectSuffix)
    {
        string output = selected == "Main" ? IndicatorResult.MainSeriesName : selected;
        var outputs = new List<string> { "MacdLine", "Signal", "Histogram" };
        string baseName = IndicatorRegistrationCatalog.FormatPreviewName(Sma(20), false, false, null, outputs);

        string actual = IndicatorRegistrationCatalog.FormatPreviewName(Sma(20), false, multiple, output, outputs);

        Assert.Equal(expectSuffix ? $"{baseName} ({output})" : baseName, actual);
    }

    [Fact]
    public void FormatPreviewName_EmptyOutputList_AddsSuffixForANonMainSelection()
    {
        string baseName = IndicatorRegistrationCatalog.FormatPreviewName(Sma(20), false, false, null, NoOutputs);

        Assert.Equal($"{baseName} (Signal)", IndicatorRegistrationCatalog.FormatPreviewName(Sma(20), false, true, "Signal", NoOutputs));
    }
}

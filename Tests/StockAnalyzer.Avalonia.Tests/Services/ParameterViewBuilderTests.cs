using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Moq;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Interfaces;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Templates;
using Xunit;

namespace StockAnalyzer.Avalonia.Tests.Services;

/// <summary>
/// Coverage for ParameterViewBuilder's row-building logic. The hiddenTags parameter is a general
/// extensibility point (currently unused by any tag - see ParameterViewBuilder.Build's doc comment)
/// and is asserted here to have no effect, regardless of what is passed.
/// </summary>
[Collection("LocalizationSharedState")]
public class ParameterViewBuilderTests
{
    private static TextBlock? FindLabel(Control built, string labelText)
    {
        var expectedLoc = LocalizationManager.Instance.Get($"Param_{labelText}") ?? labelText;
        var stackPanel = Assert.IsType<StackPanel>(built);
        foreach (var child in stackPanel.Children)
        {
            var rowBorder = Assert.IsType<Border>(child);
            var rowGrid = Assert.IsType<Grid>(rowBorder.Child);
            var labelCell = (Border)rowGrid.Children[0];
            var label = (TextBlock)labelCell.Child!;
            if (label.Text == labelText || label.Text == expectedLoc) return label;
        }
        return null;
    }

    [AvaloniaFact]
    public void Build_WithoutHiddenTags_IncludesPeriodRow()
    {
        var builder = new ParameterViewBuilder();
        var parameter = new CoreSmaParameter { Period = 20 };

        var result = builder.Build(parameter, Array.Empty<string>());

        Assert.NotNull(FindLabel(result, "Period"));
    }

    [AvaloniaFact]
    public void Build_WithAnyHiddenTags_StillIncludesPeriodRow()
    {
        // hiddenTags no longer filters anything (Dynamic Period Driver's tag-based row hiding was
        // removed - see ParameterViewBuilder.Build's doc comment); passing any value must be a no-op.
        var builder = new ParameterViewBuilder();
        var parameter = new CoreSmaParameter { Period = 20 };

        var result = builder.Build(parameter, new[] { "SomeTag" });

        Assert.NotNull(FindLabel(result, "Period"));
    }

    [AvaloniaFact]
    public void Build_AllParameterTypes_BuildsSuccessfullyWithoutCrashing()
    {
        var builder = new ParameterViewBuilder();
        var baseType = typeof(StockAnalyzer.Core.Models.CoreIndicatorParameterBase);
        var types = baseType.Assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && baseType.IsAssignableFrom(t))
            .OrderBy(t => t.Name);

        foreach (var type in types)
        {
            var instance = Activator.CreateInstance(type);
            Assert.NotNull(instance);
            var control = builder.Build(instance);
            Assert.NotNull(control);
        }
    }

    [AvaloniaFact]
    public void Build_WithCorrelationParameter_RendersComparisonSymbolAutoCompleteBox()
    {
        var builder = new ParameterViewBuilder();
        var parameter = new CoreCorrelationParameter { Period = 20, ComparisonSymbol = "MSFT" };

        var control = builder.Build(parameter);
        var stackPanel = Assert.IsType<StackPanel>(control);

        var autoCompleteBoxFound = false;
        foreach (var child in stackPanel.Children)
        {
            if (child is Border b && b.Child is Grid g)
            {
                var input = g.Children.FirstOrDefault(c => Grid.GetColumn((Control)c) == 1);
                if (input is AutoCompleteBox ab)
                {
                    autoCompleteBoxFound = true;
                    Assert.Equal("MSFT", ab.Text);
                    Assert.Equal("Price vs Volume", ab.Watermark);
                    Assert.NotNull(ab.ItemTemplate);
                }
            }
        }

        Assert.True(autoCompleteBoxFound, "Expected to find an AutoCompleteBox for ComparisonSymbol property.");
    }

    [AvaloniaFact]
    public void Build_WithTwoColumnFields_RendersResponsiveFormPanelWithFields()
    {
        var builder = new ParameterViewBuilder();
        var parameter = new CoreSmaParameter { Period = 25 };

        var control = builder.Build(parameter, Array.Empty<string>(), ParameterFormLayout.TwoColumnFields);
        var panel = Assert.IsType<StockAnalyzer.Avalonia.Views.Controls.ResponsiveFormPanel>(control);

        Assert.NotEmpty(panel.Children);
        var field = Assert.IsType<StackPanel>(panel.Children[0]);
        var label = Assert.IsType<TextBlock>(field.Children[0]);
        var expectedLoc = LocalizationManager.Instance.Get("Param_Period") ?? "Period";
        Assert.True(label.Text == "Period" || label.Text == expectedLoc);

        var nud = Assert.IsType<NumericUpDown>(field.Children[1]);
        Assert.Equal(double.NaN, nud.Width);
        Assert.Equal(25, nud.Value);

        // Verify two-way binding writes through
        nud.Value = 30;
        Assert.Equal(30, parameter.Period);
    }

    [AvaloniaFact]
    public void Build_WithTwoColumnFields_SetsFullWidthOnCategoryHeaders()
    {
        var builder = new ParameterViewBuilder();
        var parameter = new CoreIchimokuParameter();

        var control = builder.Build(parameter, Array.Empty<string>(), ParameterFormLayout.TwoColumnFields);
        var panel = Assert.IsType<StockAnalyzer.Avalonia.Views.Controls.ResponsiveFormPanel>(control);

        var headers = panel.Children.OfType<Border>().ToList();
        if (headers.Count > 0)
        {
            foreach (var header in headers)
            {
                Assert.True(StockAnalyzer.Avalonia.Views.Controls.ResponsiveFormPanel.GetIsFullWidth(header));
            }
        }
    }

    [AvaloniaFact]
    public void Build_WithMarketBreadthParameter_SortsMetricModeAndExpandsInlineComboBoxWidth()
    {
        var builder = new ParameterViewBuilder();
        var parameter = new CoreMarketBreadthParameter { MetricMode = MarketBreadthMetricMode.Cvi };

        var control = builder.Build(parameter, Array.Empty<string>(), ParameterFormLayout.InlineLabel);
        var stackPanel = Assert.IsType<StackPanel>(control);

        ComboBox? metricCombo = null;
        AutoCompleteBox? universeBox = null;
        foreach (var child in stackPanel.Children)
        {
            if (child is Border b && b.Child is Grid g)
            {
                var input = g.Children.FirstOrDefault(c => Grid.GetColumn((Control)c) == 1);
                if (input is ComboBox cb && cb.SelectedItem is MarketBreadthMetricMode)
                {
                    metricCombo = cb;
                }
                else if (input is AutoCompleteBox ab)
                {
                    universeBox = ab;
                }
            }
        }

        Assert.NotNull(universeBox);
        Assert.Equal("List / Filter", universeBox!.Watermark);

        Assert.NotNull(metricCombo);
        Assert.Equal(double.NaN, metricCombo!.Width);
        Assert.Equal(220, metricCombo.MinWidth);
        Assert.NotNull(metricCombo.ItemTemplate);

        var actualOrder = metricCombo.ItemsSource!.Cast<MarketBreadthMetricMode>().ToList();
        var expectedOrder = Enum.GetValues<MarketBreadthMetricMode>()
            .OrderBy(m => ParameterViewBuilder.ResolveEnumDisplayText(m), StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(m => (int)m)
            .ToList();
        Assert.Equal(expectedOrder, actualOrder);

        metricCombo.SelectedItem = MarketBreadthMetricMode.Trin;
        Assert.Equal(MarketBreadthMetricMode.Trin, parameter.MetricMode);
    }

    [AvaloniaFact]
    public void Build_WithoutEnumDisplaySort_PreservesDeclarationOrderAndDefaultWidth()
    {
        var builder = new ParameterViewBuilder();
        var parameter = new CoreVwapParameter();

        var control = builder.Build(parameter, Array.Empty<string>(), ParameterFormLayout.InlineLabel);
        var stackPanel = Assert.IsType<StackPanel>(control);

        ComboBox? enumCombo = null;
        foreach (var child in stackPanel.Children)
        {
            if (child is Border b && b.Child is Grid g)
            {
                var input = g.Children.FirstOrDefault(c => Grid.GetColumn((Control)c) == 1);
                if (input is ComboBox cb)
                {
                    enumCombo = cb;
                    break;
                }
            }
        }

        Assert.NotNull(enumCombo);
        Assert.Equal(140, enumCombo!.Width);
        Assert.Equal(Enum.GetValues<VwapResetPeriod>().Cast<object>().ToList(), enumCombo.ItemsSource!.Cast<object>().ToList());
    }

    [AvaloniaFact]
    public void Build_WithInlineBoolParameters_DoesNotDuplicateLabelInCheckBoxContent()
    {
        var builder = new ParameterViewBuilder();
        var parameter = CoreCandlePatternParameter.CreateFor(StockAnalyzer.Core.Models.IndicatorType.CandleHammer);

        var control = builder.Build(parameter, Array.Empty<string>(), ParameterFormLayout.InlineLabel);
        var stackPanel = Assert.IsType<StackPanel>(control);

        var checkBoxRows = stackPanel.Children
            .OfType<Border>()
            .Select(b => b.Child as Grid)
            .Where(g => g != null && g.Children.Count >= 2 && Grid.GetColumn((Control)g.Children[1]) == 1 && g.Children[1] is CheckBox)
            .ToList();

        Assert.NotEmpty(checkBoxRows);
        foreach (var rowGrid in checkBoxRows)
        {
            var labelCell = Assert.IsType<Border>(rowGrid!.Children[0]);
            var label = Assert.IsType<TextBlock>(labelCell.Child);
            var checkBox = Assert.IsType<CheckBox>(rowGrid.Children[1]);

            Assert.False(string.IsNullOrWhiteSpace(label.Text));
            Assert.Null(checkBox.Content);
            Assert.Equal(label.Text, global::Avalonia.Automation.AutomationProperties.GetName(checkBox));
        }
    }


    [AvaloniaTheory]
    [InlineData(ParameterFormLayout.InlineLabel, true, "en")]
    [InlineData(ParameterFormLayout.InlineLabel, false, "en")]
    [InlineData(ParameterFormLayout.TwoColumnFields, true, "en")]
    [InlineData(ParameterFormLayout.TwoColumnFields, false, "en")]
    [InlineData(ParameterFormLayout.InlineLabel, true, "ja")]
    [InlineData(ParameterFormLayout.InlineLabel, false, "ja")]
    [InlineData(ParameterFormLayout.TwoColumnFields, true, "ja")]
    [InlineData(ParameterFormLayout.TwoColumnFields, false, "ja")]
    public void FormationBars_RejectsRawInputBeforeModelWriteAndAcceptsCorrection(
        ParameterFormLayout layout, bool enter, string language)
    {
        var loc = LocalizationManager.Instance;
        string previousLanguage = loc.CurrentLanguage;
        loc.Initialize(language);
        var parameter = new CoreTripleReversalParameter
        {
            MinTripleTopFormationBars = 11,
            MinTripleBottomFormationBars = 19
        };
        var root = new ParameterViewBuilder().Build(parameter, Array.Empty<string>(), layout);
        var window = new Window { Content = root, Width = 800, Height = 400 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var fields = root.GetVisualDescendants().OfType<NumericUpDown>().ToArray();
            var labels = root.GetVisualDescendants().OfType<TextBlock>().Select(label => label.Text).ToArray();
            // Japanese label for minimum triple-top formation span.
            Assert.Contains(language == "ja" ? "\u4E09\u5C71\u306E\u6700\u5C0F\u5F62\u6210\u8DB3\u6570" : "Triple Top Min. Span (bars)", labels);
            // Japanese label for minimum triple-bottom formation span.
            Assert.Contains(language == "ja" ? "\u4E09\u5E95\u306E\u6700\u5C0F\u5F62\u6210\u8DB3\u6570" : "Triple Bottom Min. Span (bars)", labels);
            var top = Assert.Single(fields.Where(field => field.Value == 11));
            var bottom = Assert.Single(fields.Where(field => field.Value == 19));
            string reason = language == "ja"
                // Japanese integer-range rejection message.
                ? "5\uFF5E119 \u306E\u6574\u6570\u3092\u5165\u529B\u3057\u3066\u304F\u3060\u3055\u3044\u3002\u76F4\u524D\u306E\u5024\u3092\u7DAD\u6301\u3057\u307E\u3057\u305F\u3002"
                : "Enter an integer from 5 to 119. The previous value was kept.";

            TestField(top, bottom, () => parameter.MinTripleTopFormationBars,
                () => parameter.MinTripleBottomFormationBars);
            TestField(bottom, top, () => parameter.MinTripleBottomFormationBars,
                () => parameter.MinTripleTopFormationBars);

            var saved = Assert.IsType<CoreTripleReversalParameter>(parameter.Clone());
            Assert.Equal(9, saved.MinTripleTopFormationBars);
            Assert.Equal(9, saved.MinTripleBottomFormationBars);

            void TestField(NumericUpDown field, NumericUpDown other, Func<int> model, Func<int> otherModel)
            {
                int previous = model();
                int unchanged = otherModel();
                var box = Assert.Single(field.GetVisualDescendants().OfType<TextBox>());
                foreach (var raw in new[] { "5.5", "0", "120", "4", "-1", "", "abc", "2147483648", "5.0" })
                {
                    TypeRaw(raw, previous);
                    Commit();
                    Assert.Equal(previous.ToString(), box.Text);
                    Assert.Equal((decimal)previous, field.Value);
                    Assert.Equal(previous, model());
                    Assert.Equal(unchanged, otherModel());
                    Assert.Contains(root.GetVisualDescendants().OfType<TextBlock>(),
                        label => label.IsVisible && label.Text == reason);
                }

                foreach (int valid in new[] { 5, 119, 9 })
                {
                    TypeRaw(valid.ToString(), previous);
                    Commit();
                    Assert.Equal(valid.ToString(), box.Text);
                    Assert.Equal((decimal)valid, field.Value);
                    Assert.Equal(valid, model());
                    Assert.Equal(unchanged, otherModel());
                    Assert.DoesNotContain(root.GetVisualDescendants().OfType<TextBlock>(),
                        label => label.IsVisible && label.Text == reason);
                    previous = valid;
                }

                void TypeRaw(string raw, int expected)
                {
                    Assert.True(box.Focus());
                    box.SelectAll();
                    if (raw.Length == 0)
                    {
                        window.KeyPress(Key.Back, RawInputModifiers.None);
                        window.KeyRelease(Key.Back, RawInputModifiers.None);
                    }
                    else
                    {
                        // Character-by-character input catches premature acceptance of a numeric prefix.
                        foreach (char ch in raw)
                        {
                            window.KeyTextInput(ch.ToString());
                            Dispatcher.UIThread.RunJobs();
                            Assert.Equal(expected, model());
                        }
                    }
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(raw, box.Text);
                    Assert.Equal(expected, model());
                    Assert.Equal((decimal)expected, field.Value);
                }

                void Commit()
                {
                    if (enter)
                    {
                        window.KeyPress(Key.Enter, RawInputModifiers.None);
                        window.KeyRelease(Key.Enter, RawInputModifiers.None);
                    }
                    else
                    {
                        Assert.True(other.Focus());
                    }
                    Dispatcher.UIThread.RunJobs();
                }
            }
        }
        finally
        {
            window.Close();
            loc.Initialize(previousLanguage);
        }
    }


    [AvaloniaTheory]
    [InlineData(ParameterFormLayout.InlineLabel, true, "en")]
    [InlineData(ParameterFormLayout.InlineLabel, true, "ja")]
    [InlineData(ParameterFormLayout.InlineLabel, false, "en")]
    [InlineData(ParameterFormLayout.InlineLabel, false, "ja")]
    [InlineData(ParameterFormLayout.TwoColumnFields, true, "en")]
    [InlineData(ParameterFormLayout.TwoColumnFields, true, "ja")]
    [InlineData(ParameterFormLayout.TwoColumnFields, false, "en")]
    [InlineData(ParameterFormLayout.TwoColumnFields, false, "ja")]
    public void BoundaryFormationBars_AllSevenRejectInvalidRawInput(ParameterFormLayout layout, bool enter, string language)
    {
        var loc=LocalizationManager.Instance;
        string original=loc.CurrentLanguage;
        loc.Initialize(language);
        var p=new CoreBoundaryBreakoutParameter();
        string[] keys=["Rectangle","RisingWedge","FallingWedge","AscendingTriangle","DescendingTriangle","SymmetricTriangle","Pennant"];
        var props=keys.Select(k=>p.GetType().GetProperty("Min"+k+"FormationBars")!).ToArray();
        for(int i=0;i<props.Length;i++) props[i].SetValue(p, 7+i);
        var root = new ParameterViewBuilder().Build(p,Array.Empty<string>(),layout);
        var win=new Window {Content=root,Width=900,Height=650};
        try
        {
            win.Show(); Dispatcher.UIThread.RunJobs();
            var controls=root.GetVisualDescendants().OfType<NumericUpDown>().ToArray();
            var fields=props.Select(property=>Assert.Single(controls.Where(c=>c.Value==(int)property.GetValue(p)!))).ToArray();
            var labels=root.GetVisualDescendants().OfType<TextBlock>().ToArray();
            for(int i=0;i<keys.Length;i++)
            {
                var field=fields[i]; var other=fields[(i+1)%keys.Length];
                int max=keys[i]=="Pennant" ? 16:61;
                string label=loc.Get("Param_"+props[i].Name);
                Assert.NotEqual("Param_"+props[i].Name,label);
                Assert.Contains(labels,x=>x.Text==label);
                var box=Assert.Single(field.GetVisualDescendants().OfType<TextBox>());
                var reason=string.Format(System.Globalization.CultureInfo.InvariantCulture,loc.Get("Param_FormationBarsInvalid"),4,max);
                foreach(var raw in new[]{"5.5","0","3","-1","", "abc","2147483648",(max+1).ToString(System.Globalization.CultureInfo.InvariantCulture),"4",max.ToString(System.Globalization.CultureInfo.InvariantCulture),"9"})
                {
                    int[] old=props.Select(x=>(int)x.GetValue(p)!).ToArray();
                    Assert.True(box.Focus()); box.SelectAll();
                    if(raw.Length==0) {win.KeyPress(Key.Back,RawInputModifiers.None);win.KeyRelease(Key.Back,RawInputModifiers.None);}
                    foreach(char ch in raw)
                    {
                        win.KeyTextInput(ch.ToString()); Dispatcher.UIThread.RunJobs();
                        Assert.Equal(old,props.Select(x=>(int)x.GetValue(p)!));
                    }
                    Dispatcher.UIThread.RunJobs(); Assert.Equal(raw,box.Text);
                    if(enter) {win.KeyPress(Key.Enter,RawInputModifiers.None);win.KeyRelease(Key.Enter,RawInputModifiers.None);}
                    else Assert.True(other.Focus());
                    Dispatcher.UIThread.RunJobs();
                    bool valid=int.TryParse(raw,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out int v) && v>=4 && v<=max;
                    int expected=valid ? v : old[i];old[i]=expected;
                    Assert.Equal(old,props.Select(x=>(int)x.GetValue(p)!)); Assert.Equal((decimal)expected,field.Value);
                    Assert.Equal(expected.ToString(System.Globalization.CultureInfo.InvariantCulture),box.Text);
                    Assert.Equal(!valid,labels.Any(x=>x.IsVisible && x.Text==reason));
                }
            }
            var clone=(CoreBoundaryBreakoutParameter)p.Clone(); Assert.All(props,x=>Assert.Equal(9,x.GetValue(clone)));
        }
        finally { win.Close();loc.Initialize(original); }
    }

    [AvaloniaTheory]
    [InlineData(ParameterFormLayout.InlineLabel, true, false)]
    [InlineData(ParameterFormLayout.TwoColumnFields, false, false)]
    [InlineData(ParameterFormLayout.InlineLabel, false, true)]
    [InlineData(ParameterFormLayout.TwoColumnFields, true, true)]
    public void FormationBars_UsesInvariantCultureUnderCustomThreadSigns(ParameterFormLayout layout, bool enter, bool boundary)
    {
        var previousCulture = System.Globalization.CultureInfo.CurrentCulture;
        var culture = (System.Globalization.CultureInfo.GetCultureInfo("de-DE").Clone() as System.Globalization.CultureInfo)!;
        culture.NumberFormat.PositiveSign = "p";
        culture.NumberFormat.NegativeSign = "~";
        System.Globalization.CultureInfo.CurrentCulture = culture;
        Window? window = null;
        try
        {
            CoreIndicatorParameterBase parameter = boundary
                ? new CoreBoundaryBreakoutParameter { MinRectangleFormationBars = 11, MinRisingWedgeFormationBars = 19 }
                : new CoreTripleReversalParameter { MinTripleTopFormationBars = 11, MinTripleBottomFormationBars = 19 };
            Func<int> first = boundary ? () => ((CoreBoundaryBreakoutParameter)parameter).MinRectangleFormationBars
                : () => ((CoreTripleReversalParameter)parameter).MinTripleTopFormationBars;
            Func<int> second = boundary ? () => ((CoreBoundaryBreakoutParameter)parameter).MinRisingWedgeFormationBars
                : () => ((CoreTripleReversalParameter)parameter).MinTripleBottomFormationBars;
            var root = new ParameterViewBuilder().Build(parameter, Array.Empty<string>(), layout);
            window = new Window { Content = root, Width = 900, Height = 650 };
            window.Show(); Dispatcher.UIThread.RunJobs();
            var fields = root.GetVisualDescendants().OfType<NumericUpDown>().ToArray();
            var field = Assert.Single(fields.Where(x => x.Value == 11));
            var other = Assert.Single(fields.Where(x => x.Value == 19));
            var box = Assert.Single(field.GetVisualDescendants().OfType<TextBox>());
            string reason = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                LocalizationManager.Instance.Get("Param_FormationBarsInvalid"), field.Minimum, field.Maximum);
            void Commit(string raw, int prior, int expected, bool rejected)
            {
                Assert.True(box.Focus()); box.SelectAll();
                window.KeyTextInput(raw); Dispatcher.UIThread.RunJobs();
                Assert.Equal(prior, first()); Assert.Equal(19, second()); Assert.Equal(raw, box.Text);
                if (enter)
                {
                    window.KeyPress(Key.Enter, RawInputModifiers.None);
                    window.KeyRelease(Key.Enter, RawInputModifiers.None);
                }
                else Assert.True(other.Focus());
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(expected, first()); Assert.Equal(19, second());
                Assert.Equal((decimal)expected, field.Value);
                Assert.Equal(expected.ToString(System.Globalization.CultureInfo.InvariantCulture), box.Text);
                Assert.Equal(rejected, root.GetVisualDescendants().OfType<TextBlock>().Any(x => x.IsVisible && x.Text == reason));
            }
            Commit("p10", 11, 11, true);
            Commit("~1", 11, 11, true);
            Commit("5,5", 11, 11, true);
            Commit("+9", 11, 9, false);
            Assert.Equal(19, second());
            Assert.True(field.IsSet(NumericUpDown.NumberFormatProperty));
            Assert.Same(System.Globalization.CultureInfo.InvariantCulture.NumberFormat, field.NumberFormat);
            Assert.All(fields, x => Assert.Same(System.Globalization.CultureInfo.InvariantCulture.NumberFormat, x.NumberFormat));
            Assert.Equal(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Range: {field.Minimum} - {field.Maximum}"),
                ToolTip.GetTip(field));
        }
        finally
        {
            window?.Close();
            System.Globalization.CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [AvaloniaFact]
    public void FormationBars_RejectedFieldDoesNotBlockAnotherFieldFromSaving()
    {
        var dialogService = new Mock<IDialogService>();
        var toastService = new Mock<IToastNotificationService>();
        var templateService = new Mock<ITemplateService>();
        templateService.Setup(s => s.GetAllAsync<IndicatorTemplate>(TemplateType.Indicator))
            .ReturnsAsync(new List<IndicatorTemplate>());
        var userDefaults = new Mock<IIndicatorUserDefaultService>();
        userDefaults.Setup(s => s.LoadUserDefaults())
            .Returns(new Dictionary<IndicatorType, CoreIndicatorSettings>());
        using var vm = new IndicatorSettingsDialogViewModel(dialogService.Object,
            IndicatorFactory.Default, toastService.Object, templateService.Object, userDefaults.Object);
        var original = new CoreTripleReversalParameter
        {
            MinTripleTopFormationBars = 11,
            MinTripleBottomFormationBars = 19
        };
        vm.Initialize(new[] { new CoreIndicatorSettings
        {
            TypeEnum = IndicatorType.TripleReversal,
            ParameterObject = original
        } });
        var parameter = Assert.IsType<CoreTripleReversalParameter>(vm.SelectedIndicator!.ParameterObject);
        var root = new ParameterViewBuilder().Build(parameter, Array.Empty<string>(), ParameterFormLayout.TwoColumnFields);
        var window = new Window { Content = root, Width = 800, Height = 400 };
        CoreTripleReversalParameter? saved = null;
        vm.OnApplyCallback = settings => saved = Assert.IsType<CoreTripleReversalParameter>(
            Assert.Single(settings).ParameterObject?.Clone());
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var fields = root.GetVisualDescendants().OfType<NumericUpDown>().ToArray();
            var top = Assert.Single(fields.Where(field => field.Value == 11));
            var bottom = Assert.Single(fields.Where(field => field.Value == 19));
            var topBox = Assert.Single(top.GetVisualDescendants().OfType<TextBox>());
            var bottomBox = Assert.Single(bottom.GetVisualDescendants().OfType<TextBox>());
            Assert.True(topBox.Focus());
            topBox.SelectAll();
            window.KeyTextInput("5.5"); // Whole-string input also covers pasted text.
            Assert.True(bottomBox.Focus());
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("11", topBox.Text);
            Assert.Equal(11, parameter.MinTripleTopFormationBars);

            bottomBox.SelectAll();
            window.KeyTextInput("17");
            window.KeyPress(Key.Enter, RawInputModifiers.None);
            window.KeyRelease(Key.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("17", bottomBox.Text);
            Assert.Equal(17, parameter.MinTripleBottomFormationBars);
            string reason = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                LocalizationManager.Instance.Get("Param_FormationBarsInvalid"), 5, 119);
            Assert.Single(root.GetVisualDescendants().OfType<TextBlock>()
                .Where(label => label.IsVisible && label.Text == reason));

            Assert.True(vm.ApplyCommand.CanExecute(null));
            vm.ApplyCommand.Execute(null);
            Assert.NotNull(saved);
            Assert.Equal(11, saved.MinTripleTopFormationBars);
            Assert.Equal(17, saved.MinTripleBottomFormationBars);
            saved = null;
            Assert.True(vm.SaveCommand.CanExecute(null));
            vm.SaveCommand.Execute(null);
            Assert.NotNull(saved);
            Assert.Equal(11, saved.MinTripleTopFormationBars);
            Assert.Equal(17, saved.MinTripleBottomFormationBars);
            Assert.Equal(11, original.MinTripleTopFormationBars);
            Assert.Equal(19, original.MinTripleBottomFormationBars);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(ParameterFormLayout.InlineLabel)]
    [InlineData(ParameterFormLayout.TwoColumnFields)]
    public void NonFormationInteger_RetainsExistingImmediateBinding(ParameterFormLayout layout)
    {
        var parameter = new CoreSmaParameter { Period = 20 };
        var root = new ParameterViewBuilder().Build(parameter, Array.Empty<string>(), layout);
        var window = new Window { Content = root, Width = 600, Height = 300 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var field = Assert.Single(root.GetVisualDescendants().OfType<NumericUpDown>());
            var box = Assert.Single(field.GetVisualDescendants().OfType<TextBox>());
            Assert.True(box.Focus());
            box.SelectAll();
            window.KeyTextInput("30");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(30, parameter.Period);
            Assert.Equal(30m, field.Value);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Build_WithTwoColumnFieldsBoolParameter_RetainsLabelInCheckBoxContent()
    {
        var builder = new ParameterViewBuilder();
        var parameter = new CoreStructureTrendParameter();

        var control = builder.Build(parameter, Array.Empty<string>(), ParameterFormLayout.TwoColumnFields);
        var panel = Assert.IsType<StockAnalyzer.Avalonia.Views.Controls.ResponsiveFormPanel>(control);

        var checkBox = Assert.Single(panel.Children.OfType<CheckBox>());
        var content = checkBox.Content?.ToString();
        Assert.False(string.IsNullOrWhiteSpace(content));
    }

    [AvaloniaTheory]
    [InlineData(typeof(CoreRectangleParameter), 61, ParameterFormLayout.InlineLabel, "en")]
    [InlineData(typeof(CoreRisingWedgeParameter), 61, ParameterFormLayout.TwoColumnFields, "ja")]
    [InlineData(typeof(CoreFallingWedgeParameter), 61, ParameterFormLayout.InlineLabel, "en")]
    [InlineData(typeof(CoreAscendingTriangleParameter), 61, ParameterFormLayout.TwoColumnFields, "ja")]
    [InlineData(typeof(CoreDescendingTriangleParameter), 61, ParameterFormLayout.InlineLabel, "en")]
    [InlineData(typeof(CoreSymmetricTriangleParameter), 61, ParameterFormLayout.TwoColumnFields, "ja")]
    [InlineData(typeof(CorePennantParameter), 16, ParameterFormLayout.InlineLabel, "en")]
    [InlineData(typeof(CorePennantParameter), 16, ParameterFormLayout.TwoColumnFields, "ja")]
    public void SplitBoundaryParameters_UseStrictFormationBarsEditor_WithPerTypeBounds(
        Type paramType, int expectedMax, ParameterFormLayout layout, string language)
    {
        var loc = LocalizationManager.Instance;
        string original = loc.CurrentLanguage;
        loc.Initialize(language);
        Window? window = null;
        try
        {
            var parameter = (CoreBoundaryPatternParameterBase)Activator.CreateInstance(paramType)!;
            parameter.MinFormationBars = 7;

            var root = new ParameterViewBuilder().Build(parameter, Array.Empty<string>(), layout);
            window = new Window { Content = root, Width = 800, Height = 400 };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var field = Assert.Single(root.GetVisualDescendants().OfType<NumericUpDown>());
            Assert.Equal(4m, field.Minimum);
            Assert.Equal((decimal)expectedMax, field.Maximum);
            Assert.Equal(7m, field.Value);

            string expectedLabel = loc.Get("Param_MinFormationBars");
            Assert.NotEqual("Param_MinFormationBars", expectedLabel);
            Assert.Contains(root.GetVisualDescendants().OfType<TextBlock>(), tb => tb.Text == expectedLabel);

            var box = Assert.Single(field.GetVisualDescendants().OfType<TextBox>());
            string rejectionReason = string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                loc.Get("Param_FormationBarsInvalid"), 4, expectedMax);

            // Out-of-range value (e.g., 17 for Pennant or 62 for others) must be rejected without mutating the model.
            Assert.True(box.Focus());
            box.SelectAll();
            window.KeyTextInput((expectedMax + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(7, parameter.MinFormationBars);
            window.KeyPress(Key.Enter, RawInputModifiers.None);
            window.KeyRelease(Key.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(7, parameter.MinFormationBars);
            Assert.Equal(7m, field.Value);
            Assert.Contains(root.GetVisualDescendants().OfType<TextBlock>(), tb => tb.IsVisible && tb.Text == rejectionReason);

            // Valid upper bound must commit cleanly.
            Assert.True(box.Focus());
            box.SelectAll();
            window.KeyTextInput(expectedMax.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Dispatcher.UIThread.RunJobs();
            window.KeyPress(Key.Enter, RawInputModifiers.None);
            window.KeyRelease(Key.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(expectedMax, parameter.MinFormationBars);
            Assert.Equal((decimal)expectedMax, field.Value);
            Assert.DoesNotContain(root.GetVisualDescendants().OfType<TextBlock>(), tb => tb.IsVisible && tb.Text == rejectionReason);
        }
        finally
        {
            window?.Close();
            loc.Initialize(original);
        }
    }
}



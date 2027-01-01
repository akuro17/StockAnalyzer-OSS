using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Threading;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Avalonia.ViewModels.Dialogs;
using StockAnalyzer.Core.Models.Screener;
using StockAnalyzer.Core.Services.Watchlist;

namespace StockAnalyzer.Avalonia.Converters;

/// <summary>View-scoped operator labels; neither template replaces the bound operator.</summary>
public sealed class FilterOperatorLabelConverter : IMultiValueConverter, INotifyPropertyChanged
{
    private const string FormatKey = "Filter_Operator_Format";
    private static readonly object SelectedFaceParameter = new();
    public event PropertyChangedEventHandler? PropertyChanged;
    public int Revision { get; private set; }
    public IDataTemplate PopupTemplate { get; }
    public IDataTemplate SelectedTemplate { get; }

    public FilterOperatorLabelConverter()
    {
        PopupTemplate = MakeTemplate(TextTrimming.None);
        SelectedTemplate = MakeTemplate(TextTrimming.CharacterEllipsis, SelectedFaceParameter);
    }

    private FuncDataTemplate<object> MakeTemplate(TextTrimming trimming, object? parameter = null) => new((_, _) =>
    {
        var label = new TextBlock { TextTrimming = trimming, TextAlignment = TextAlignment.Left };
        label.Bind(TextBlock.TextProperty, new MultiBinding
        {
            Converter = this,
            ConverterParameter = parameter,
            Bindings = { new Binding("."), new Binding(nameof(Revision)) { Source = this } }
        });
        return label;
    });

    internal static void BindLifetime(Control view)
    {
        var labels = (FilterOperatorLabelConverter)view.Resources["OperatorLabels"]!;
        var locale = LocalizationManager.Instance;
        void Refresh(object? sender, EventArgs e)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => { if (view.IsLoaded) Refresh(sender, e); });
                return;
            }
            labels.Revision++;
            labels.PropertyChanged?.Invoke(labels, new PropertyChangedEventArgs(nameof(Revision)));
        }
        void Start(object? sender, EventArgs e) { locale.LocaleChanged += Refresh; Refresh(null, e); }
        void Stop(object? sender, EventArgs e) => locale.LocaleChanged -= Refresh;
        // A Window is already a visual root when its constructor runs; use its open/close lifetime.
        if (view is Window window)
        {
            window.Opened += Start;
            window.Closed += Stop;
        }
        else
        {
            view.AttachedToVisualTree += Start;
            view.DetachedFromVisualTree += Stop;
        }
    }

    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        object? item = values.Count > 0 ? values[0] : null;
        if (ReferenceEquals(parameter, SelectedFaceParameter)) return Canonical(item);
        string label = Format(item);
        // The hint binding triggers updates on field/mode changes; on a locale reload read it afresh.
        if (values.Count > 3 && values[3] is FilterRuleViewModel rule &&
            rule.OperatorHint is string hint && !string.IsNullOrWhiteSpace(hint))
            return label.Length == 0 ? hint : label + "\n" + hint;
        return label;
    }

    private static string Canonical(object? item) => item switch
    {
        ComparisonOperator op when Enum.IsDefined(op) => op.ToSymbolString(),
        ComparisonOperator op => ((int)op).ToString(CultureInfo.InvariantCulture),
        string text => text,
        _ => string.Empty
    };

    internal static string Format(object? item, Func<string, string?>? english = null)
    {
        string canonical = Canonical(item);
        if (!FilterOperatorCatalog.Labels.TryGetValue(canonical, out var meta)) return canonical;
        var locale = LocalizationManager.Instance;
        english ??= LocalizationManager.EnglishValue;
        string name = locale.TryGet(meta.LocaleKey, out var active) && !string.IsNullOrWhiteSpace(active)
            ? active : english(meta.LocaleKey) ?? meta.LocaleKey[FilterOperatorCatalog.LabelKeyPrefix.Length..];
        if (meta.Symbol is null) return name;
        string format = locale.TryGet(FormatKey, out var pattern) && !string.IsNullOrWhiteSpace(pattern)
            ? pattern : english(FormatKey) ?? "{0} ({1})";
        return string.Format(CultureInfo.InvariantCulture, format, meta.Symbol, name);
    }
}

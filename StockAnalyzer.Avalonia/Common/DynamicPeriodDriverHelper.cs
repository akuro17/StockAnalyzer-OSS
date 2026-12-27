using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;

namespace StockAnalyzer.Avalonia.Common;

/// <summary>
/// Single Source of Truth for the HasDynamicPeriodDriver / HiddenParameterTags computed-property pair,
/// shared by IndicatorSettingsDialogViewModel and IndicatorPropertiesViewModel.
/// </summary>
public static class DynamicPeriodDriverHelper
{
    /// <summary>
    /// Whether the given indicator currently has a dynamic period driver assigned.
    /// </summary>
    public static bool GetHasDynamicPeriodDriver(CoreIndicatorSettings? settings) =>
        settings != null && !string.IsNullOrEmpty(settings.DynamicPeriodIndicatorId);

    /// <summary>
    /// Whether the given parameter object exposes a period-related category or property name that can be
    /// dynamically modulated. SSoT for gating Dynamic Period Driver capability across setting dialogs.
    /// </summary>
    public static bool GetSupportsDynamicPeriod(object? parameterObject)
    {
        if (parameterObject == null) return false;

        var properties = parameterObject.GetType()
            .GetProperties(BindingFlags.Public | BindingFlags.Instance);

        foreach (var p in properties)
        {
            var cat = p.GetCustomAttribute<CategoryAttribute>()?.Category?.Trim();
            if (!string.IsNullOrEmpty(cat))
            {
                if (string.Equals(cat, "Periods", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cat, "ROC Periods", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cat, "SMA Periods", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cat, "Waveform", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cat, "Smoothing", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cat, "Moving Average Cross", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cat, "EMA", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(cat, "MACD", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            var name = p.Name;
            if (name.EndsWith("Period", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("Sample", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Period", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "KPeriod", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "DPeriod", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Slowing", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Parameter tags to hide in the reflection-based settings panel. Always empty: Period stays
    /// visible/editable even while a Dynamic Period Driver is active, because
    /// AdaptiveSmoothingHelper.CalculateAdaptiveSma falls back to the static Period value (as
    /// defaultPeriod) for bars where the driver has no value yet (e.g. its own warm-up window),
    /// so the static Period still affects calculation results and must stay user-editable. The
    /// hasDynamicPeriodDriver parameter is kept for call-site compatibility with
    /// IndicatorSettingsDialogViewModel/IndicatorPropertiesViewModel. ParameterViewBuilder's
    /// generic hiddenTags parameter is kept as an extensibility point for a possible future tag.
    /// </summary>
    public static IReadOnlyCollection<string> GetHiddenParameterTags(bool hasDynamicPeriodDriver) =>
        Array.Empty<string>();

    /// <summary>
    /// Applies a HasDynamicPeriodDriver checkbox toggle to settings.DynamicPeriodIndicatorId: turning it on
    /// auto-selects the first available driver (if any); turning it off clears the driver id. Returns false
    /// (leaving settings unchanged) when turning on but no driver candidate is available, so the caller can
    /// still raise PropertyChanged for the checkbox to re-sync its visual state with the unchanged getter value.
    /// </summary>
    public static bool TrySetHasDynamicPeriodDriver(
        CoreIndicatorSettings settings,
        ObservableCollection<IndicatorReferenceOption> availableDrivers,
        bool value)
    {
        if (value)
        {
            if (string.IsNullOrEmpty(settings.DynamicPeriodIndicatorId))
            {
                var firstDriver = availableDrivers.FirstOrDefault(o => o.Id != null);
                if (firstDriver == null) return false;
                settings.DynamicPeriodIndicatorId = firstDriver.Id;
            }
        }
        else
        {
            settings.DynamicPeriodIndicatorId = null;
        }

        return true;
    }
}


// Runtime state belongs to one live chart collection. The public collection API and saved
// settings remain unchanged. A modal edit holds only its uncommitted choices.
internal sealed class DynamicPeriodSettingsCollection : ObservableCollection<CoreIndicatorSettings>
{
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Queue<PendingApply>> _pending = new();
    private readonly List<WeakReference<DynamicPeriodEditSession>> _editors = new();
    internal long Generation { get; private set; }
    internal ImmutableDictionary<string, DynamicPeriodBinding> Bindings { get; private set; } =
        ImmutableDictionary<string, DynamicPeriodBinding>.Empty.WithComparers(StringComparer.Ordinal);
    internal IReadOnlyDictionary<string, IIndicatorResult>? Proof { get; private set; }

    internal DynamicPeriodEditSession BeginEdit(Action refresh)
    {
        var editor = new DynamicPeriodEditSession(this, refresh);
        _editors.Add(new(editor));
        return editor;
    }

    internal sealed record PendingApply(DynamicPeriodEditSession Editor, long Generation,
        ImmutableDictionary<string, DynamicPeriodBinding> Bindings);

    internal void Stage(object payload, PendingApply pending)
    {
        _pending.GetOrCreateValue(payload).Enqueue(pending);
    }

    internal PendingApply? Consume(object payload)
    {
        if (!_pending.TryGetValue(payload, out var queue)) return null;
        var pending = queue.Dequeue();
        if (queue.Count == 0) _pending.Remove(payload);
        return pending.Generation == Generation ? pending : null;
    }

    internal bool Finish(PendingApply? pending, IReadOnlyDictionary<string, string>? remap = null)
    {
        if (pending is null) return false;
        var before = Bindings;
        foreach (var (id, binding) in pending.Bindings)
        {
            var consumerId = Remap(id);
            var driverId = Remap(binding.DriverId);
            if (this.Any(s => s.Id == consumerId && s.DynamicPeriodIndicatorId == driverId))
                Bindings = Bindings.SetItem(consumerId, binding with { DriverId = driverId });
        }
        bool changed = !ReferenceEquals(before, Bindings);
        if (changed) InvalidateProof();
        pending.Editor.Accept(Generation, remap);
        return changed;

        string Remap(string id) => remap != null && remap.TryGetValue(id, out var mapped) ? mapped : id;
    }

    internal void ValidateLiveBinding(CoreIndicatorSettings changed)
    {
        Bindings = Bindings.RemoveRange(Bindings.Where(pair =>
        {
            if (pair.Key != changed.Id && pair.Value.DriverId != changed.Id) return false;
            var consumer = this.FirstOrDefault(s => s.Id == pair.Key);
            if (consumer == null || consumer.DynamicPeriodIndicatorId != pair.Value.DriverId) return true;
            var driver = this.FirstOrDefault(s => s.Id == pair.Value.DriverId);
            return driver != null && DynamicPeriodSeriesResolver.CanonicalRequest(consumer, driver) != pair.Value.SeriesName;
        }).Select(pair => pair.Key));
        InvalidateProof();
    }

    internal void InvalidateProof()
    {
        Generation++;
        ClearCalculationProof();
    }

    internal void ClearCalculationProof()
    {
        Proof = null;
        RefreshEditors();
    }

    internal bool RemoveConsumerBinding(string id)
    {
        if (!Bindings.ContainsKey(id)) return false;
        Bindings = Bindings.Remove(id);
        InvalidateProof();
        return true;
    }

    internal void InvalidateEdge(string id)
    {
        Bindings = Bindings.RemoveRange(Bindings.Where(pair =>
            pair.Key == id || pair.Value.DriverId == id).Select(pair => pair.Key));
        InvalidateProof();
    }

    internal void PublishProof(long generation, IReadOnlyDictionary<string, IIndicatorResult> results)
    {
        if (generation != Generation) return;
        Proof = results;
        RefreshEditors();
    }

    private void RefreshEditors()
    {
        for (int i = _editors.Count - 1; i >= 0; i--)
        {
            if (_editors[i].TryGetTarget(out var editor)) editor.Refresh();
            else _editors.RemoveAt(i);
        }
    }

    protected override void OnCollectionChanged(System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
        {
            Bindings = Bindings.Clear();
            InvalidateProof();
        }
        else if (e.Action != System.Collections.Specialized.NotifyCollectionChangedAction.Move)
        {
            if (e.OldItems != null)
                foreach (CoreIndicatorSettings item in e.OldItems) InvalidateEdge(item.Id);
            InvalidateProof();
        }
        base.OnCollectionChanged(e);
    }
}

internal sealed class DynamicPeriodReferenceOption(CoreIndicatorSettings driver) : IndicatorReferenceOption
{
    internal CoreIndicatorSettings Driver { get; } = driver;
}

internal sealed class DynamicPeriodEditSession
{
    private readonly DynamicPeriodSettingsCollection _owner;
    private readonly Action _refresh;
    private long _generation;
    private IReadOnlyDictionary<string, string>? _remap;
    private ImmutableDictionary<string, DynamicPeriodBinding> _choices =
        ImmutableDictionary<string, DynamicPeriodBinding>.Empty.WithComparers(StringComparer.Ordinal);

    internal DynamicPeriodEditSession(DynamicPeriodSettingsCollection owner, Action refresh)
    {
        _owner = owner;
        _generation = owner.Generation;
        _refresh = refresh;
    }

    internal void Refresh() => _refresh();

    internal void Choose(CoreIndicatorSettings consumer, IndicatorReferenceOption? choice, Action edit)
    {
        bool current = _generation == _owner.Generation;
        edit();
        // The legacy message path may now contain the editor's exact setting instance.
        // Keep a deliberate edit staged, not published, when only its own mutation
        // advanced this owner's generation. Unrelated/stale editors never renew consent.
        if (current && _owner.Any(s => ReferenceEquals(s, consumer))) _generation = _owner.Generation;
        _choices = _choices.Remove(consumer.Id);
        if (current && _generation == _owner.Generation && choice is DynamicPeriodReferenceOption selected && selected.Id != consumer.Id)
            _choices = _choices.SetItem(consumer.Id, new(selected.Driver.Id,
                DynamicPeriodSeriesResolver.CanonicalRequest(consumer, selected.Driver)));
    }

    internal void Toggle(CoreIndicatorSettings consumer, Action edit)
    {
        bool current = _generation == _owner.Generation;
        string? previous = consumer.DynamicPeriodIndicatorId;
        edit();
        if (current && _owner.Any(s => ReferenceEquals(s, consumer))) _generation = _owner.Generation;
        if (consumer.DynamicPeriodIndicatorId != previous) Forget(consumer.Id);
    }

    internal void Forget(string consumerId) => _choices = _choices.Remove(consumerId);
    internal void Clear() => _choices = _choices.Clear();

    internal void Stage(object payload, IEnumerable<CoreIndicatorSettings> settings)
    {
        var choices = _choices.RemoveRange(_choices.Where(pair =>
            !settings.Any(s => s.Id == pair.Key && s.DynamicPeriodIndicatorId == pair.Value.DriverId)).Select(pair => pair.Key));
        _choices = _choices.Clear(); // An Apply never replays a previous deliberate choice.
        if (_generation == _owner.Generation)
            _owner.Stage(payload, new(this, _generation, choices));
    }

    internal void Accept(long generation, IReadOnlyDictionary<string, string>? remap)
    {
        _generation = generation;
        _remap = remap;
    }

    internal bool IsNative(CoreIndicatorSettings consumer, CoreIndicatorSettings driver)
    {
        if (_generation != _owner.Generation || _owner.Proof is not { } proof ||
            !proof.TryGetValue(Map(driver.Id), out var result) || !result.IsSuccessful) return false;
        while (result is StockAnalyzer.Avalonia.Views.Chart.IChartResultProjection projection)
            result = projection.ProjectionSource;
        DynamicPeriodBinding? binding;
        if (_choices.TryGetValue(consumer.Id, out var choice) && choice.DriverId == driver.Id)
            binding = choice;
        else if (consumer.DynamicPeriodIndicatorId != driver.Id)
            binding = new(driver.Id, DynamicPeriodSeriesResolver.CanonicalRequest(consumer, driver));
        else if (_owner.Bindings.TryGetValue(Map(consumer.Id), out var live) && live.DriverId == Map(driver.Id))
            binding = live with { DriverId = driver.Id };
        else
            binding = null;
        var resolution = DynamicPeriodSeriesResolver.Resolve(consumer, driver, result, binding, static () => Array.Empty<decimal?>());
        return resolution.Native && resolution.Values.Count > 0 && result.HasSeries(resolution.SeriesName);
    }

    private string Map(string id) => _remap != null && _remap.TryGetValue(id, out var mapped) ? mapped : id;
}

using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StockAnalyzer.Core.Models;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;

namespace StockAnalyzer.Avalonia.ViewModels;

public partial class DataWindowItemViewModel : ViewModelBase
{
    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _value = string.Empty;

    [ObservableProperty]
    private IndicatorColor _color;

    [ObservableProperty]
    private bool _isExpanded = true;

    [ObservableProperty]
    private bool _isEnabled = true;

    [ObservableProperty]
    private bool _hasChildren = false;

    [ObservableProperty]
    private bool _useCustomColor = false;

    [ObservableProperty]
    private bool _showCheckbox = true;

    /// <summary>
    /// ID of the associated indicator. 
    /// Can be a string GUID or an IndicatorType name for group headers.
    /// </summary>
    [ObservableProperty]
    private string? _associateId;

    [ObservableProperty]
    private IRelayCommand? _toggleVisibilityCommand;

    [ObservableProperty]
    private IRelayCommand? _toggleGroupVisibilityCommand;

    [ObservableProperty]
    private IRelayCommand? _toggleGroupAllOnCommand;

    [ObservableProperty]
    private IRelayCommand? _toggleGroupAllOffCommand;

    [ObservableProperty]
    private IRelayCommand? _toggleAllOnCommand;

    [ObservableProperty]
    private IRelayCommand? _toggleAllOffCommand;

    [ObservableProperty]
    private IRelayCommand? _openSettingsCommand;


    public ObservableCollection<DataWindowItemViewModel> Children { get; } = new DiagnosticChildren();
    internal DiagnosticChildren InformationalChildren => (DiagnosticChildren)Children;
}

// Ordinary collection operations still use ObservableCollection unchanged. Only the prepared
// diagnostic suffix uses the same per-item notification sequence with pre-allocated arguments.
internal sealed class DiagnosticChildren : ObservableCollection<DataWindowItemViewModel>
{
    private sealed record PreparedRow(DiagnosticChildren Owner, DataWindowItemViewModel Row, int Index,
        NotifyCollectionChangedEventArgs Add, NotifyCollectionChangedEventArgs Remove);
    private static readonly PropertyChangedEventArgs CountChanged = new(nameof(Count));
    private static readonly PropertyChangedEventArgs IndexerChanged = new("Item[]");
    private PreparedRow[]? _prepared;
    private int _attached;
    internal long PreparedRevision { get; private set; } = -1;
    internal int PreparedStart { get; private set; } = -1;
    internal int PreparedCount => _prepared?.Length ?? 0;

    internal void Prepare(int start, long revision, IReadOnlyList<DataWindowItemViewModel> rows)
    {
        if (!DetachPrepared(true) || Count != start || rows.Count == 0) return;
        var prepared = new PreparedRow[rows.Count];
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            int index = start + i;
            prepared[i] = new(this, row, index,
                new(NotifyCollectionChangedAction.Add, row, index),
                new(NotifyCollectionChangedAction.Remove, row, index));
        }
        if (Items is List<DataWindowItemViewModel> storage) storage.EnsureCapacity(start + rows.Count);
        _prepared = prepared;
        PreparedStart = start;
        PreparedRevision = revision;
    }

    internal bool DetachPrepared(bool release)
    {
        if (_prepared != null)
        {
            while (_attached > 0)
            {
                var row = _prepared[_attached - 1];
                // Validate the precise old item, absolute index, and owner before changing storage.
                if (!ReferenceEquals(row.Owner, this) || Count - 1 != row.Index ||
                    !ReferenceEquals(Items[row.Index], row.Row)) return false;
                CheckReentrancy();
                Items.RemoveAt(row.Index);
                _attached--;
                OnPropertyChanged(CountChanged);
                OnPropertyChanged(IndexerChanged);
                OnCollectionChanged(row.Remove);
            }
        }
        if (release)
        {
            _prepared = null;
            PreparedStart = -1;
            PreparedRevision = -1;
        }
        return true;
    }

    internal bool MatchesPreparedGroup(int offset, int length, string indicatorId)
    {
        if (_prepared == null || offset < 0 || length > _prepared.Length - offset) return false;
        for (int i = 0; i < length; i++)
            if (!string.Equals(_prepared[offset + i].Row.AssociateId, indicatorId, StringComparison.Ordinal)) return false;
        return true;
    }

    internal int AttachPrepared(int start, long revision)
    {
        if (_prepared == null || start != PreparedStart || revision != PreparedRevision || Count != start + _attached)
            return 0;
        while (_attached < _prepared.Length)
        {
            var row = _prepared[_attached];
            if (!ReferenceEquals(row.Owner, this) || Count != row.Index) return _attached;
            CheckReentrancy();
            Items.Add(row.Row);
            _attached++;
            OnPropertyChanged(CountChanged);
            OnPropertyChanged(IndexerChanged);
            OnCollectionChanged(row.Add);
        }
        return _attached;
    }
}

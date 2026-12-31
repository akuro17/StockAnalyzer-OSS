using System;
using System.Collections.Generic;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using StockAnalyzer.Avalonia.Services;
using StockAnalyzer.Core.Models.HistoryCorrection;
using StockAnalyzer.Core.Services.HistoryCorrection;
using StockAnalyzer.Core.Services.UserSeries;

namespace StockAnalyzer.Avalonia.ViewModels.Dialogs;

/// <summary>
/// Presentation &amp; inline-editing row view model over <see cref="HistorySourceRow"/> for the History DataGrid.
/// Keeps N2/N0 formatting on read-only display getters while supporting direct cell edits in <c>*Input</c> properties
/// and preserving untouched <c>RawFloat32Bits</c> when unmodified.
/// </summary>
public sealed class HistoryGridRowViewModel : ObservableObject
{
    private readonly string _initialOpen;
    private readonly string _initialHigh;
    private readonly string _initialLow;
    private readonly string _initialClose;
    private readonly string _initialVolume;

    private string _openInput;
    private string _highInput;
    private string _lowInput;
    private string _closeInput;
    private string _volumeInput;

    public HistoryGridRowViewModel(HistorySourceRow source, bool isInsertedRow = false)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        IsInsertedRow = isInsertedRow;

        _openInput = _initialOpen = FormatEditablePrice(source.Open);
        _highInput = _initialHigh = FormatEditablePrice(source.High);
        _lowInput = _initialLow = FormatEditablePrice(source.Low);
        _closeInput = _initialClose = FormatEditablePrice(source.Close);
        _volumeInput = _initialVolume = FormatEditableVolume(source.Volume);
    }

    public static HistoryGridRowViewModel CreateInserted(DateOnly day, decimal open, decimal high, decimal low, decimal close, long volume)
    {
        var row = new HistorySourceRow(
            SnapshotOrdinal: -1,
            Day: day,
            OriginalTimestamp: day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
            IsDateMissingOrUnsupported: false,
            Open: new HistoryPriceCell(HistoryCellState.Valid, open),
            High: new HistoryPriceCell(HistoryCellState.Valid, high),
            Low: new HistoryPriceCell(HistoryCellState.Valid, low),
            Close: new HistoryPriceCell(HistoryCellState.Valid, close),
            Volume: new HistoryVolumeCell(HistoryCellState.Valid, volume),
            IsInvalid: false,
            IsNonMonotonic: false,
            IsAmbiguousDay: false,
            ReasonCodes: Array.Empty<string>());
        return new HistoryGridRowViewModel(row, isInsertedRow: true);
    }

    public HistorySourceRow Source { get; }
    public bool IsInsertedRow { get; }
    public Action? DirtyStateChanged { get; set; }

    public int SnapshotOrdinal => Source.SnapshotOrdinal;
    public DateOnly? Day => Source.Day;
    public bool IsInvalid => Source.IsInvalid;
    public bool IsNonMonotonic => Source.IsNonMonotonic;
    public bool IsAmbiguousDay => Source.IsAmbiguousDay;
    public bool IsAbnormal => Source.IsAbnormal;
    public IReadOnlyList<string> ReasonCodes => Source.ReasonCodes;
    public string ReasonsDisplay => Source.ReasonCodes.Count == 0 ? string.Empty : string.Join(", ", Source.ReasonCodes);

    public bool IsOpenDirty => IsInsertedRow || !string.Equals(_openInput.Trim(), _initialOpen, StringComparison.Ordinal);
    public bool IsHighDirty => IsInsertedRow || !string.Equals(_highInput.Trim(), _initialHigh, StringComparison.Ordinal);
    public bool IsLowDirty => IsInsertedRow || !string.Equals(_lowInput.Trim(), _initialLow, StringComparison.Ordinal);
    public bool IsCloseDirty => IsInsertedRow || !string.Equals(_closeInput.Trim(), _initialClose, StringComparison.Ordinal);
    public bool IsVolumeDirty => IsInsertedRow || !string.Equals(_volumeInput.Trim(), _initialVolume, StringComparison.Ordinal);
    public bool IsModified => IsInsertedRow || IsOpenDirty || IsHighDirty || IsLowDirty || IsCloseDirty || IsVolumeDirty;

    public string OpenInput
    {
        get => _openInput;
        set
        {
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _openInput, normalized))
            {
                OnPropertyChanged(nameof(IsModified));
                DirtyStateChanged?.Invoke();
            }
        }
    }

    public string HighInput
    {
        get => _highInput;
        set
        {
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _highInput, normalized))
            {
                OnPropertyChanged(nameof(IsModified));
                DirtyStateChanged?.Invoke();
            }
        }
    }

    public string LowInput
    {
        get => _lowInput;
        set
        {
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _lowInput, normalized))
            {
                OnPropertyChanged(nameof(IsModified));
                DirtyStateChanged?.Invoke();
            }
        }
    }

    public string CloseInput
    {
        get => _closeInput;
        set
        {
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _closeInput, normalized))
            {
                OnPropertyChanged(nameof(IsModified));
                DirtyStateChanged?.Invoke();
            }
        }
    }

    public string VolumeInput
    {
        get => _volumeInput;
        set
        {
            string normalized = value ?? string.Empty;
            if (SetProperty(ref _volumeInput, normalized))
            {
                OnPropertyChanged(nameof(IsModified));
                DirtyStateChanged?.Invoke();
            }
        }
    }

    public string DateDisplay
    {
        get
        {
            if (Source.Day is { } day)
            {
                return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }

            return Source.IsDateMissingOrUnsupported && Source.OriginalTimestamp is null
                ? ResolveLabel("History_Cell_Missing", "(missing)")
                : ResolveLabel("History_Cell_Invalid", "(invalid)");
        }
    }

    public string OpenDisplay => FormatPriceCell(Source.Open);
    public string HighDisplay => FormatPriceCell(Source.High);
    public string LowDisplay => FormatPriceCell(Source.Low);
    public string CloseDisplay => FormatPriceCell(Source.Close);
    public string VolumeDisplay => FormatVolumeCell(Source.Volume);

    public void ApplyInsertedValues(decimal open, decimal high, decimal low, decimal close, long volume)
    {
        _openInput = open.ToString("0.############################", CultureInfo.InvariantCulture);
        _highInput = high.ToString("0.############################", CultureInfo.InvariantCulture);
        _lowInput = low.ToString("0.############################", CultureInfo.InvariantCulture);
        _closeInput = close.ToString("0.############################", CultureInfo.InvariantCulture);
        _volumeInput = volume.ToString(CultureInfo.InvariantCulture);
        OnPropertyChanged(nameof(OpenInput));
        OnPropertyChanged(nameof(HighInput));
        OnPropertyChanged(nameof(LowInput));
        OnPropertyChanged(nameof(CloseInput));
        OnPropertyChanged(nameof(VolumeInput));
        OnPropertyChanged(nameof(IsModified));
        DirtyStateChanged?.Invoke();
    }

    public bool TryBuildInlineEdit(out HistoryInlineRowEdit? edit, out string? error)
    {
        edit = null;
        if (!Day.HasValue)
        {
            error = ResolveLabel("History_Error_RowMissingDate", "Cannot save row without a valid date.");
            return false;
        }

        if (!IsModified)
        {
            error = null;
            return true;
        }

        HistoryFieldMask mask = HistoryFieldMask.None;
        decimal? open = null, high = null, low = null, close = null;
        long? volume = null;
        string dayStr = Day.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        if (IsOpenDirty)
        {
            if (!TryParseEditablePrice(_openInput, out decimal val, out string? pErr))
            {
                error = $"{dayStr} {ResolveLabel("Col_Open", "Open")}: {pErr}";
                return false;
            }
            mask |= HistoryFieldMask.Open;
            open = val;
        }

        if (IsHighDirty)
        {
            if (!TryParseEditablePrice(_highInput, out decimal val, out string? pErr))
            {
                error = $"{dayStr} {ResolveLabel("Col_High", "High")}: {pErr}";
                return false;
            }
            mask |= HistoryFieldMask.High;
            high = val;
        }

        if (IsLowDirty)
        {
            if (!TryParseEditablePrice(_lowInput, out decimal val, out string? pErr))
            {
                error = $"{dayStr} {ResolveLabel("Col_Low", "Low")}: {pErr}";
                return false;
            }
            mask |= HistoryFieldMask.Low;
            low = val;
        }

        if (IsCloseDirty)
        {
            if (!TryParseEditablePrice(_closeInput, out decimal val, out string? pErr))
            {
                error = $"{dayStr} {ResolveLabel("Col_Close", "Close")}: {pErr}";
                return false;
            }
            mask |= HistoryFieldMask.Close;
            close = val;
        }

        if (IsVolumeDirty)
        {
            if (!TryParseEditableVolume(_volumeInput, allowEmptyAsZero: IsInsertedRow, out long volVal, out string? vErr))
            {
                error = $"{dayStr} {ResolveLabel("Col_Volume", "Volume")}: {vErr}";
                return false;
            }
            mask |= HistoryFieldMask.Volume;
            volume = volVal;
        }

        if (mask == HistoryFieldMask.None)
        {
            error = null;
            return true;
        }

        edit = new HistoryInlineRowEdit(Day.Value, mask, open, high, low, close, volume, IsInsertedRow);
        error = null;
        return true;
    }

    public static bool TryParseEditablePrice(string? text, out decimal value, out string? error)
    {
        value = 0m;
        string clean = (text ?? string.Empty).Trim().Replace(",", string.Empty, StringComparison.Ordinal);
        if (string.IsNullOrEmpty(clean))
        {
            error = ResolveLabel("History_Error_ValueEmpty", "Value is empty.");
            return false;
        }

        if (!decimal.TryParse(clean, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
        {
            error = FormatLabel("History_Error_InvalidNumber", "Invalid number '{0}'.", text ?? string.Empty);
            return false;
        }

        if (!HistoryBinary32Codec.TryEncodeExactDecimalToBinary32(value, out _, out _, out string? encErr))
        {
            error = ResolveLabel("History_Error_FloatRange", encErr ?? "Value is out of float range.");
            return false;
        }

        error = null;
        return true;
    }

    public static bool TryParseEditableVolume(string? text, bool allowEmptyAsZero, out long value, out string? error)
    {
        value = 0L;
        string clean = (text ?? string.Empty).Trim().Replace(",", string.Empty, StringComparison.Ordinal);
        if (string.IsNullOrEmpty(clean))
        {
            if (allowEmptyAsZero)
            {
                error = null;
                return true;
            }
            error = ResolveLabel("History_Error_VolumeEmpty", "Volume is empty.");
            return false;
        }

        if (!UserSeriesCellParser.TryParseVolume(clean, out value) || value < 0)
        {
            error = FormatLabel("History_Error_VolumeInvalid", "Volume must be a non-negative integer ('{0}').", text ?? string.Empty);
            return false;
        }

        error = null;
        return true;
    }

    private static string FormatEditablePrice(HistoryPriceCell cell) => cell.State switch
    {
        HistoryCellState.Valid when cell.DecimalValue is { } dec => dec.ToString("0.############################", CultureInfo.InvariantCulture),
        HistoryCellState.NonFinite when !string.IsNullOrWhiteSpace(cell.RawText) => cell.RawText,
        _ => string.Empty,
    };

    private static string FormatEditableVolume(HistoryVolumeCell cell) => cell.State switch
    {
        HistoryCellState.Valid when cell.Int64Value is { } v => v.ToString(CultureInfo.InvariantCulture),
        HistoryCellState.Valid when cell.RawDecimalValue is { } dec => dec.ToString("0.############################", CultureInfo.InvariantCulture),
        HistoryCellState.NonFinite when !string.IsNullOrWhiteSpace(cell.RawText) => cell.RawText,
        _ => string.Empty,
    };

    private static string FormatPriceCell(HistoryPriceCell cell) => cell.State switch
    {
        HistoryCellState.Valid when cell.DecimalValue is { } dec => dec.ToString("N2", CultureInfo.CurrentCulture),
        HistoryCellState.Missing => ResolveLabel("History_Cell_Missing", "(missing)"),
        HistoryCellState.NonFinite => !string.IsNullOrWhiteSpace(cell.RawText) ? cell.RawText : ResolveLabel("History_Cell_Invalid", "(invalid)"),
        _ => ResolveLabel("History_Cell_Invalid", "(invalid)"),
    };

    private static string FormatVolumeCell(HistoryVolumeCell cell) => cell.State switch
    {
        HistoryCellState.Valid when cell.HasFractionalRawValue && cell.RawDecimalValue is { } rawDec => rawDec.ToString(CultureInfo.CurrentCulture),
        HistoryCellState.Valid when cell.Int64Value is { } v => v.ToString("N0", CultureInfo.CurrentCulture),
        HistoryCellState.Valid when cell.RawDecimalValue is { } rawDec => rawDec.ToString(CultureInfo.CurrentCulture),
        HistoryCellState.Missing => ResolveLabel("History_Cell_Missing", "(missing)"),
        HistoryCellState.NonFinite => !string.IsNullOrWhiteSpace(cell.RawText) ? cell.RawText : ResolveLabel("History_Cell_Invalid", "(invalid)"),
        _ => ResolveLabel("History_Cell_Invalid", "(invalid)"),
    };

    private static string ResolveLabel(string key, string fallback) =>
        LocalizationManager.Instance.TryGet(key, out string? value) ? value : fallback;

    private static string FormatLabel(string key, string fallbackFormat, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, ResolveLabel(key, fallbackFormat), args);
}

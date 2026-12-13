#nullable enable

using System;
using System.Buffers;

namespace StockAnalyzer.Core.Services.PairTrading;

/// <summary>
/// Reusable ArrayPool-backed working buffer container for pair backtest simulations.
/// Explicitly initializes all active slices on rent, exposes only length-bounded spans,
/// and guarantees idempotent pool return even if construction fails partway through.
/// </summary>
internal sealed class PairSimulationWorkspace : IDisposable
{
    private double[]? _spreadSeries;
    private decimal[]? _grossEquities;
    private decimal[]? _netEquities;
    private double[]? _grossReturns;
    private double[]? _netReturns;
    private double[]? _dynamicScratch;

    private readonly int _totalBars;
    private readonly int _tradingDays;
    private readonly int _dynamicScratchLength;
    private bool _disposed;

    internal PairSimulationWorkspace(int totalBars, int tradingDays, int dynamicScratchLength = 0)
    {
        if (totalBars < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(totalBars),
                totalBars,
                FormattableString.Invariant($"Total bars must be non-negative."));
        }

        if (tradingDays < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tradingDays),
                tradingDays,
                FormattableString.Invariant($"Trading days must be non-negative."));
        }

        if (dynamicScratchLength < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(dynamicScratchLength),
                dynamicScratchLength,
                FormattableString.Invariant($"Dynamic scratch length must be non-negative."));
        }

        _totalBars = totalBars;
        _tradingDays = tradingDays;
        _dynamicScratchLength = dynamicScratchLength;

        try
        {
            _spreadSeries = totalBars > 0
                ? ArrayPool<double>.Shared.Rent(totalBars)
                : Array.Empty<double>();
            if (totalBars > 0)
            {
                _spreadSeries.AsSpan(0, totalBars).Fill(double.NaN);
            }

            _grossEquities = tradingDays > 0
                ? ArrayPool<decimal>.Shared.Rent(tradingDays)
                : Array.Empty<decimal>();
            if (tradingDays > 0)
            {
                _grossEquities.AsSpan(0, tradingDays).Clear();
            }

            _netEquities = tradingDays > 0
                ? ArrayPool<decimal>.Shared.Rent(tradingDays)
                : Array.Empty<decimal>();
            if (tradingDays > 0)
            {
                _netEquities.AsSpan(0, tradingDays).Clear();
            }

            _grossReturns = tradingDays > 0
                ? ArrayPool<double>.Shared.Rent(tradingDays)
                : Array.Empty<double>();
            if (tradingDays > 0)
            {
                _grossReturns.AsSpan(0, tradingDays).Clear();
            }

            _netReturns = tradingDays > 0
                ? ArrayPool<double>.Shared.Rent(tradingDays)
                : Array.Empty<double>();
            if (tradingDays > 0)
            {
                _netReturns.AsSpan(0, tradingDays).Clear();
            }

            _dynamicScratch = dynamicScratchLength > 0
                ? ArrayPool<double>.Shared.Rent(dynamicScratchLength)
                : Array.Empty<double>();
            if (dynamicScratchLength > 0)
            {
                _dynamicScratch.AsSpan(0, dynamicScratchLength).Clear();
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal Span<double> SpreadSeries => GetSpan(_spreadSeries, _totalBars);

    internal Span<decimal> GrossEquities => GetSpan(_grossEquities, _tradingDays);

    internal Span<decimal> NetEquities => GetSpan(_netEquities, _tradingDays);

    internal Span<double> GrossReturns => GetSpan(_grossReturns, _tradingDays);

    internal Span<double> NetReturns => GetSpan(_netReturns, _tradingDays);

    internal Span<double> DynamicScratch => GetSpan(_dynamicScratch, _dynamicScratchLength);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ReturnIfRented(ref _spreadSeries);
        ReturnIfRented(ref _grossEquities);
        ReturnIfRented(ref _netEquities);
        ReturnIfRented(ref _grossReturns);
        ReturnIfRented(ref _netReturns);
        ReturnIfRented(ref _dynamicScratch);
    }

    private Span<T> GetSpan<T>(T[]? buffer, int length)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return buffer is null || length == 0
            ? Span<T>.Empty
            : buffer.AsSpan(0, length);
    }

    private static void ReturnIfRented<T>(ref T[]? buffer)
    {
        T[]? local = buffer;
        buffer = null;
        if (local is not null && local.Length > 0)
        {
            ArrayPool<T>.Shared.Return(local, clearArray: false);
        }
    }
}

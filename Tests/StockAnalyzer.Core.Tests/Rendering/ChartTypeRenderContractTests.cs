using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using StockAnalyzer.ZeroAllocation;
using Xunit.Abstractions;
using StockAnalyzer.Core.Models;
using StockAnalyzer.Core.Models.Indicators;
using StockAnalyzer.Core.Models.Indicators.Chart;
using StockAnalyzer.Core.Models.Parameters;
using StockAnalyzer.Core.Models.Settings;
using StockAnalyzer.Core.Rendering;
using StockAnalyzer.Core.Services;
using StockAnalyzer.Core.Strategies;
using StockAnalyzer.Core.Utilities;
using Xunit;

namespace StockAnalyzer.Core.Tests.Rendering;

public sealed class ChartTypeRenderContractTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    public void Tlb_RequestBoundariesResolveExactly(int value)
    {
        using var json = JsonDocument.Parse($$"""{"lineCount":{{value}},"minimumMove":0.5,"tolerance":0}""");
        ResolvedChartRenderSpec spec = ChartTypeRenderContract.Resolve(ChartType.ThreeLineBreak,
            ChartTypeRenderContract.ParseParameters(ChartType.ThreeLineBreak, json.RootElement), new GlobalChartSettings());
        Assert.Equal(ChartRenderAxisKind.Index, spec.AxisKind);
        Assert.Equal(value, spec.LineCount);
        Assert.Equal(0.5m, spec.MinimumMove);
        Assert.Equal(0m, spec.Tolerance);
        Assert.Equal("Request", spec.ParameterOrigin);
    }

    [Theory]
    [InlineData("{\"lineCount\":0}")]
    [InlineData("{\"lineCount\":21}")]
    [InlineData("{\"lineCount\":100}")]
    [InlineData("{\"lineCount\":\"20\"}")]
    [InlineData("{\"lineCount\":1,\"lineCount\":2}")]
    [InlineData("{\"tolerance\":-1}")]
    [InlineData("{\"fakeSmoothing\":1}")]
    [InlineData("null")]
    public void Tlb_MalformedAndUnknownInputsFailWithoutClamping(string value)
    {
        using var json = JsonDocument.Parse(value);
        Assert.ThrowsAny<ArgumentException>(() => ChartTypeRenderContract.ParseParameters(ChartType.ThreeLineBreak, json.RootElement));
    }

    [Fact]
    public void Tlb_LegacyOverlayAcceptsOneHundredLinesWithoutClampingToTwenty()
    {
        const int shortWindow = 20;
        const int longWindow = 100;
        Assert.Equal(longWindow, IndicatorDefaultConstants.BlockChartOverlayMaxLineCount);

        DateTime start = new(2024, 1, 1);
        decimal[] closes = [.. Enumerable.Range(0, longWindow + 1).Select(i => 100m + i), 150m, 99m];
        CoreCandleData[] bars = closes.Select((price, i) =>
            new CoreCandleData(start.AddDays(i), price, price, price, price, 10)).ToArray();

        IIndicatorResult CalculateOverlay(int lines)
        {
            var overlay = Assert.IsType<CoreThreeLineBreakChartIndicator>(IndicatorFactory.CreateStatic(
                IndicatorType.ThreeLineBreak, new CoreThreeLineBreakChartParameter { NumberOfLines = lines, MinimumMove = 0m }));
            Assert.True(overlay.IsOverlay);
            IIndicatorResult result = overlay.Calculate(bars);
            Assert.True(result.IsSuccessful);
            Assert.Equal(bars.Length, result.GetSeries(IndicatorResult.MainSeriesName).Count);
            Assert.Equal(bars.Length, result.GetSeries("Reversal").Count);
            Assert.Equal(bars.Length, result.GetSeries(IndicatorSeriesNames.UpTrendFlag).Count);
            return result;
        }

        static (decimal? Close, decimal? Reversal, decimal? UpTrend) State(IIndicatorResult result, int index) =>
            (result.GetSeries(IndicatorResult.MainSeriesName)[index],
             result.GetSeries("Reversal")[index],
             result.GetSeries(IndicatorSeriesNames.UpTrendFlag)[index]);

        var twenty = CalculateOverlay(shortWindow);
        var hundred = CalculateOverlay(longWindow);
        const int lastUp = longWindow;
        int firstDrop = lastUp + 1;
        int finalDrop = firstDrop + 1;

        // One hundred rising unit blocks: their lows are 100 through 199.
        // The short window starts at 180; the full window starts at 100.
        // A drop to 150 breaks only the short window. A drop to 99 breaks both.
        foreach (int i in new[] { lastUp, firstDrop, finalDrop })
        {
            output.WriteLine($"bar={i}; sourceClose={closes[i]}; 20 (close,rev,up)={State(twenty, i)}; 100-arm={State(hundred, i)}");
        }

        Assert.Equal(((decimal?)150m, (decimal?)200m, (decimal?)0m), State(twenty, firstDrop));
        Assert.Equal(((decimal?)200m, (decimal?)100m, (decimal?)1m), State(hundred, firstDrop));

        (decimal?, decimal?, decimal?) empty = (null, null, null);
        Assert.Equal(empty, State(twenty, 0));
        Assert.Equal(empty, State(hundred, 0));
        for (int i = 1; i <= lastUp; i++)
        {
            decimal close = 100m + i;
            Assert.Equal(((decimal?)close, (decimal?)Math.Max(100m, close - shortWindow), (decimal?)1m), State(twenty, i));
            Assert.Equal(((decimal?)close, (decimal?)100m, (decimal?)1m), State(hundred, i));
        }
        Assert.Equal(((decimal?)99m, (decimal?)200m, (decimal?)0m), State(twenty, finalDrop));
        Assert.Equal(((decimal?)99m, (decimal?)200m, (decimal?)0m), State(hundred, finalDrop));
    }

    [Fact]
    public void StrictRenko_AllowsExactlyCompletedBoundAndRefusesActualOverflow()
    {
        var date = new DateTime(2024, 1, 1);
        CoreCandleData Bar(int day, decimal close) => new(date.AddDays(day), close, close, close, close, 0);
        CoreCandleData[] exact = [Bar(0, 10), Bar(1, 11 + ChartConstants.MaxIteratedRenkoBricksPerBar)];
        ZeroAllocCandleData[] InAdapter(IEnumerable<CoreCandleData> source) => source.Select(
            x => new ZeroAllocCandleData(x.Timestamp, x.Open, x.High, x.Low, x.Close, (long)x.Volume)).ToArray();
        var parameters = new RenkoParameters(1m, ChartConstants.DefaultRenkoReversalBricks, ChartRoundingMode.None);
        ChartSegmentAdapter result = RenkoCalculator.CalculateStrict(InAdapter(exact), parameters,
            ChartConstants.MaxIteratedRenkoBricksPerBar, default);
        Assert.Equal(ChartConstants.MaxIteratedRenkoBricksPerBar, result.Count);
        Assert.Equal(exact[^1].Close, result.Closes.Span[^1]);
        Assert.Equal(RenkoCalculator.Calculate(InAdapter(exact), parameters).Closes.ToArray(), result.Closes.ToArray());
        CoreCandleData[] overflow = [Bar(0, 10), Bar(1, exact[^1].Close + 1)];
        ChartKernelLimitException refusal = Assert.Throws<ChartKernelLimitException>(
            () => RenkoCalculator.CalculateStrict(InAdapter(overflow), parameters,
                ChartConstants.MaxIteratedRenkoBricksPerBar + 1, default));
        output.WriteLine($"exact={result.Count}; last={result.Closes.Span[^1]}; next={refusal.Message}");
        Assert.Equal(ChartConstants.MaxIteratedRenkoBricksPerBar, RenkoConverter.Convert(overflow, 1).Count);
        var settings = new GlobalChartSettings { RenkoSizingMode = ChartSizingMode.Fixed, RenkoBrickSize = 1m };
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 10_000_000);
        CandleData[] input = overflow.Select(x => new CandleData(x.Timestamp, x.Open, x.High, x.Low, x.Close, (long)x.Volume)).ToArray();
        Assert.Equal(ChartTypeSeriesBuilder.LimitExceededCode, Assert.Throws<AiChartRenderException>(
            () => ChartTypeSeriesBuilder.Build(ChartTypeRenderContract.Resolve(ChartType.Renko, null, settings),
                input, 0, input.Length, budget)).ErrorCode);
        Assert.Equal(0, budget.CurrentReservedBytes);
    }

    // Characterization of the currently distinct GUI primary and fallback kernels, not an
    // assertion that the new image path meets GUI parity.
    [Fact]
    public void ExistingGuiRenkoKernels_DifferAtReversalBoundary()
    {
        var day = new DateTime(2024, 1, 1);
        decimal[] closes = [100m, 120m, 100m];
        var candles = closes.Select((p, i) => new CoreCandleData(day.AddDays(i), p, p, p, p, 10)).ToArray();
        var zero = closes.Select((p, i) => new ZeroAllocCandleData(day.AddDays(i), p, p, p, p, 10)).ToArray();
        var actualGui = RenkoCalculator.Calculate(zero, new RenkoParameters(BlockSize: 10m, ReversalBricks: 2));
        var fallback = RenkoConverter.Convert(candles, 10m);
        output.WriteLine("opens GUI=" + string.Join(",", actualGui.Opens.ToArray()) +
            "; fallback=" + string.Join(",", fallback.Select(x => x.Open)));
        output.WriteLine("closes GUI=" + string.Join(",", actualGui.Closes.ToArray()) +
            "; fallback=" + string.Join(",", fallback.Select(x => x.Close)));
        output.WriteLine("volumes GUI=" + string.Join(",", actualGui.Volumes.ToArray()) +
            "; fallback=" + string.Join(",", fallback.Select(x => x.Volume)));
        Assert.Equal(new[] { 120m }, actualGui.Closes.ToArray());
        Assert.Equal(new[] { 120m, 100m }, fallback.Select(x => x.Close));
    }

    [Theory]
    [InlineData(ChartType.Renko, ChartSizingMode.Fixed, false)]
    [InlineData(ChartType.Renko, ChartSizingMode.Fixed, true)]
    [InlineData(ChartType.Kagi, ChartSizingMode.Fixed, false)]
    [InlineData(ChartType.Kagi, ChartSizingMode.Percentage, true)]
    [InlineData(ChartType.Kagi, ChartSizingMode.AutoAtr, true)]
    public void TypedImageMatchesGuiStrategy_WithRawDatesOhlcvAndOriginalRanges(ChartType type, ChartSizingMode mode, bool reversal)
    {
        DateTime day = new(2024, 1, 1);
        decimal[] values = type == ChartType.Renko ? (reversal ? [100m, 120m, 90m] : [100m, 120m, 100m])
            : [100m, 103m, 98m, 97m, 104m, 100m, 110m];
        var candle = values.Select((price, i) => new CandleData(day.AddDays(i), price, price, price, price, 10)).ToArray();
        var coreCandle = candle.Select(c => new CoreCandleData(c.Timestamp, c.Open, c.High, c.Low, c.Close, c.Volume)).ToArray();
        decimal size = type == ChartType.Renko ? 10m : 2m;
        var settings = new GlobalChartSettings
        {
            RenkoSizingMode = mode, RenkoBrickSize = size, RenkoReversal = 2,
            KagiReversalMode = mode, KagiReversalAmount = size, KagiAtrPeriod = 2,
            KagiAtrMultiplier = 1m, KagiReversalPercent = 2m,
        };
        var parameters = new ChartStrategyParameters(mode, size, type == ChartType.Kagi ? 2 : settings.RenkoAtrPeriod,
            1m, type == ChartType.Kagi ? 2m : settings.RenkoBrickPercent, RenkoReversal: 2);
        IChartStrategy strategy = type == ChartType.Renko ? new RenkoChartStrategy() : new KagiChartStrategy();
        var gui = strategy.Calculate(coreCandle, parameters);
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 100_000_000);
        using var image = ChartTypeSeriesBuilder.Build(ChartTypeRenderContract.Resolve(type, null, settings),
            candle, 0, candle.Length, budget);
        Assert.Equal(gui.EffectiveSize, image.Metadata.EffectiveSize);
        Assert.Equal(gui.Adapter.Count, image.Candles.Count);
        output.WriteLine($"type={type}; mode={mode}; input={string.Join(",", values)}; size GUI={gui.EffectiveSize} image={image.Metadata.EffectiveSize}");
        for (int i = 0; i < image.Candles.Count; i++)
        {
            var c = image.Candles[i];
            var r = image.Metadata.Sources[i];
            var expected = gui.Adapter.OriginalRanges.Span[i];
            output.WriteLine($"{i}: GUI {gui.Adapter.Timestamps.Span[i]:O}/{gui.Adapter.Opens.Span[i]}/{gui.Adapter.Highs.Span[i]}/{gui.Adapter.Lows.Span[i]}/{gui.Adapter.Closes.Span[i]}/{gui.Adapter.Volumes.Span[i]}/{expected.Start}:{expected.Length} | image {c.Timestamp:O}/{c.Open}/{c.High}/{c.Low}/{c.Close}/{c.Volume}/{r.OriginalRangeStart}:{r.OriginalRangeLength}");
            Assert.Equal(gui.Adapter.Timestamps.Span[i], c.Timestamp);
            Assert.Equal(gui.Adapter.Opens.Span[i], c.Open);
            Assert.Equal(gui.Adapter.Highs.Span[i], c.High);
            Assert.Equal(gui.Adapter.Lows.Span[i], c.Low);
            Assert.Equal(gui.Adapter.Closes.Span[i], c.Close);
            Assert.Equal(gui.Adapter.Volumes.Span[i], c.Volume);
            Assert.Equal(expected.Start, r.OriginalRangeStart);
            Assert.Equal(expected.Length, r.OriginalRangeLength);
        }
        if (type == ChartType.Renko)
        {
            Assert.Equal(reversal ? new[] { 120m, 100m, 90m } : new[] { 120m }, image.Candles.Select(c => c.Close));
            Assert.Equal(20L, image.Candles[0].Volume);
        }
        else if (mode == ChartSizingMode.Percentage)
        {
            Assert.Equal(2.2m, gui.EffectiveSize); // 110 * 2 / 100
        }
    }

    [Fact]
    public void StrictKagi_ExactlyAtLimitIsComplete_ActualNextSegmentRefused()
    {
        var first = new DateTime(2024, 1, 1);
        decimal[] prices = [100m, 103m, 98m, 97m, 104m, 100m, 110m];
        ZeroAllocCandleData[] source = prices.Select((p, i) => new ZeroAllocCandleData(first.AddDays(i), p, p, p, p, 10)).ToArray();
        var parameters = new KagiParameters(2m);
        ChartSegmentAdapter expected = KagiCalculator.Calculate(source, parameters);
        Assert.Equal(6, expected.Count);
        ChartSegmentAdapter exact = KagiCalculator.CalculateStrict(source, parameters, expected.Count, default);
        Assert.Equal(expected.Closes.ToArray(), exact.Closes.ToArray());
        Assert.Equal(expected.OriginalRanges.ToArray(), exact.OriginalRanges.ToArray());
        var refused = Assert.Throws<ChartKernelLimitException>(() => KagiCalculator.CalculateStrict(source, parameters, expected.Count - 1, default));
        output.WriteLine($"Kagi exact={exact.Count}; closes={string.Join(",", exact.Closes.ToArray())}; next={refused.Message}");
    }

    [Fact]
    public void LeaseReleasedOnScopeExit_AndBudgetAndCancellationAreDistinct()
    {
        GlobalChartSettings settings = new() { RenkoSizingMode = ChartSizingMode.Fixed, RenkoBrickSize = 1m };
        ResolvedChartRenderSpec spec = ChartTypeRenderContract.Resolve(ChartType.Renko, null, settings);
        DateTime date = new(2024, 1, 1);
        CandleData[] bars = [new(date, 10, 10, 10, 10, 0), new(date.AddDays(1), 13, 13, 13, 13, 0)];
        using var budget = new ResourceBudgetCoordinator(explicitCeilingBytes: 10_000_000);
        using (ChartTypeSeries series = ChartTypeSeriesBuilder.Build(spec, bars, 0, 2, budget))
        {
            Assert.Equal(new[] { 12m, 13m }, series.Candles.Select(c => c.Close));
            Assert.Equal(new[] { 1, 1 }, series.Metadata.Sources.Select(c => c.SourceIndex));
            Assert.True(budget.CurrentReservedBytes > 0);
        }
        Assert.Equal(0, budget.CurrentReservedBytes);
        using var tooSmall = new ResourceBudgetCoordinator(explicitCeilingBytes: 1);
        Assert.Equal(ChartTypeSeriesBuilder.LimitExceededCode, Assert.Throws<AiChartRenderException>(
            () => ChartTypeSeriesBuilder.Build(spec, bars, 0, 2, tooSmall)).ErrorCode);
        Assert.Throws<OperationCanceledException>(() =>
            ChartTypeSeriesBuilder.Build(spec, bars, 0, 2, tooSmall, new CancellationToken(true)));

        using var stop = new CancellationTokenSource();
        var cancelAfterAcquire = new CancelAfterAcquireBudget(budget, stop);
        Assert.Throws<OperationCanceledException>(() => ChartTypeSeriesBuilder.Build(spec, bars, 0, 2, cancelAfterAcquire, stop.Token));
        Assert.Equal(1, cancelAfterAcquire.ReleaseCount);
        Assert.Equal(0, budget.CurrentReservedBytes);
    }

    [Theory]
    [InlineData(ChartType.Renko, "success", 8)]
    [InlineData(ChartType.Renko, "cancel-after-rent", 8)]
    [InlineData(ChartType.Renko, "cancel-after-generation", 8)]
    [InlineData(ChartType.Renko, "output-cap", 8)]
    [InlineData(ChartType.Kagi, "success", 9)]
    [InlineData(ChartType.Kagi, "cancel-after-rent", 9)]
    [InlineData(ChartType.Kagi, "cancel-after-generation", 9)]
    [InlineData(ChartType.Kagi, "arithmetic-exception", 9)]
    public void StrictKernel_ReturnsEachActualPoolBufferAndReservationOnce(ChartType type, string mode, int expectedRents)
    {
        DateTime date = new(2024, 1, 1);
        decimal[] closes = mode switch
        {
            "output-cap" => [10, 12 + (decimal)ChartConstants.MaxIteratedRenkoBricksPerBar],
            "arithmetic-exception" => [10, 10, decimal.MinValue],
            _ => [10, 13, 8, 15, 9],
        };
        CandleData[] bars = closes.Select((p, i) => new CandleData(date.AddDays(i), p, p, p, p, 0)).ToArray();
        var settings = new GlobalChartSettings
        {
            RenkoSizingMode = ChartSizingMode.Fixed, RenkoBrickSize = 1,
            KagiReversalMode = ChartSizingMode.Fixed, KagiReversalAmount = 1,
        };
        ResolvedChartRenderSpec spec = ChartTypeRenderContract.Resolve(type, null, settings);
        using var underlying = new ResourceBudgetCoordinator(explicitCeilingBytes: 10_000_000);
        var budget = new CountedBudget(underlying);
        using var cancellation = new CancellationTokenSource();
        using var observer = new StrictPoolObserver(cancellation, mode == "cancel-after-rent" ? expectedRents : 0,
            cancelOnFirstReturn: mode == "cancel-after-generation");
        ChartTypeSeries? series = null;
        Exception? failure = null;
        observer.Start();
        try
        {
            series = ChartTypeSeriesBuilder.Build(spec, bars, 0, bars.Length, budget, cancellation.Token);
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        finally
        {
            observer.Stop();
        }

        long heldOnReturn = budget.CurrentReservedBytes;
        int elements = series?.Candles.Count ?? 0;
        series?.Dispose();
        if (mode == "success")
        {
            Assert.Null(failure);
            Assert.True(elements > 0);
            Assert.True(heldOnReturn > 0);
        }
        else
        {
            Assert.Null(series);
            Assert.Equal(0, heldOnReturn);
            if (mode is "cancel-after-rent" or "cancel-after-generation")
            {
                Assert.Equal(expectedRents, observer.RentsAtCancellation);
                Assert.Equal(mode == "cancel-after-generation" ? 1 : 0, observer.ReturnsAtCancellation);
                Assert.Equal(cancellation.Token, Assert.IsType<OperationCanceledException>(failure).CancellationToken);
            }
            else if (mode == "output-cap")
            {
                Assert.Equal(ChartTypeSeriesBuilder.LimitExceededCode, Assert.IsType<AiChartRenderException>(failure).ErrorCode);
            }
            else Assert.IsType<OverflowException>(failure);
        }

        Assert.Equal(expectedRents, observer.Rents);
        Assert.Equal(expectedRents, observer.Returns);
        Assert.Equal(0, observer.UnmatchedEvents);
        Assert.Empty(observer.Outstanding);
        Assert.Equal(1, budget.Acquires);
        Assert.Equal(1, budget.Releases);
        Assert.Equal(0, budget.CurrentReservedBytes);
        output.WriteLine($"type={type}; mode={mode}; input={string.Join(",", closes)}; rents/returns={observer.Rents}/{observer.Returns}; unmatched={observer.UnmatchedEvents}; outstanding={observer.Outstanding.Count}; cancellationAtRent={observer.RentsAtCancellation}; alreadyReturnedWhenCancelled={observer.ReturnsAtCancellation}; acquires/releases={budget.Acquires}/{budget.Releases}; heldOnReturn={heldOnReturn}; heldAfterDispose={budget.CurrentReservedBytes}; elements={elements}; result={failure?.GetType().Name ?? "success"}; detail={failure?.Message}");
    }

    private sealed class StrictPoolObserver(CancellationTokenSource cancellation, int cancelAtRent, bool cancelOnFirstReturn) : System.Diagnostics.Tracing.EventListener
    {
        private int _observedThread;
        public HashSet<(int Pool, int Buffer)> Outstanding { get; } = [];
        public int Rents { get; private set; }
        public int Returns { get; private set; }
        public int UnmatchedEvents { get; private set; }
        public int RentsAtCancellation { get; private set; }
        public int ReturnsAtCancellation { get; private set; }

        public void Start() => _observedThread = Environment.CurrentManagedThreadId;
        public void Stop() => _observedThread = 0;

        protected override void OnEventSourceCreated(System.Diagnostics.Tracing.EventSource eventSource)
        {
            if (eventSource.Name == "System.Buffers.ArrayPoolEventSource")
                EnableEvents(eventSource, System.Diagnostics.Tracing.EventLevel.Verbose);
        }

        protected override void OnEventWritten(System.Diagnostics.Tracing.EventWrittenEventArgs args)
        {
            if (_observedThread == 0 || _observedThread != Environment.CurrentManagedThreadId ||
                args.Payload is not { Count: >= 3 } payload || payload[0] is not int buffer || payload[2] is not int pool)
                return;
            if (args.EventName == "BufferRented")
            {
                Rents++;
                if (!Outstanding.Add((pool, buffer))) UnmatchedEvents++;
                if (cancelAtRent != 0 && Rents == cancelAtRent)
                {
                    RentsAtCancellation = Rents;
                    cancellation.Cancel();
                }
            }
            else if (args.EventName == "BufferReturned")
            {
                Returns++;
                if (!Outstanding.Remove((pool, buffer))) UnmatchedEvents++;
                // The pre-sized strict kernels return buffers only after all emissions.
                if (cancelOnFirstReturn && Returns == 1)
                {
                    RentsAtCancellation = Rents;
                    ReturnsAtCancellation = Returns;
                    cancellation.Cancel();
                }
            }
        }
    }

    private sealed class CountedBudget(ResourceBudgetCoordinator coordinator) : IResourceBudgetCoordinator
    {
        public long EffectiveCeilingBytes => coordinator.EffectiveCeilingBytes;
        public long CurrentReservedBytes => coordinator.CurrentReservedBytes;
        public int Acquires { get; private set; }
        public int Releases { get; private set; }

        public bool TryAcquire(long estimatedBytes, out IDisposable? lease)
        {
            if (!coordinator.TryAcquire(estimatedBytes, out IDisposable? accepted))
            {
                lease = null;
                return false;
            }
            Acquires++;
            lease = new ObservedLease(() => { Releases++; accepted!.Dispose(); });
            return true;
        }

        public System.Threading.Tasks.ValueTask<IDisposable> AcquireAsync(long estimatedBytes, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("This probe exercises only strict synchronous conversion.");
        private sealed class ObservedLease(Action release) : IDisposable
        {
            public void Dispose() => release();
        }
    }

    private sealed class CancelAfterAcquireBudget(ResourceBudgetCoordinator coordinator, CancellationTokenSource stop) : IResourceBudgetCoordinator
    {
        public long EffectiveCeilingBytes => coordinator.EffectiveCeilingBytes;
        public long CurrentReservedBytes => coordinator.CurrentReservedBytes;
        public int ReleaseCount { get; private set; }

        public bool TryAcquire(long estimatedBytes, out IDisposable? lease)
        {
            if (!coordinator.TryAcquire(estimatedBytes, out IDisposable? accepted))
            {
                lease = null;
                return false;
            }
            lease = new CallbackLease(() => { ReleaseCount++; accepted!.Dispose(); });
            stop.Cancel();
            return true;
        }

        public System.Threading.Tasks.ValueTask<IDisposable> AcquireAsync(long estimatedBytes, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("This probe checks synchronous typed image admission only.");
        private sealed class CallbackLease(Action release) : IDisposable
        {
            public void Dispose() => release();
        }
    }
}

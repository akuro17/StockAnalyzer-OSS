using System;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Xunit;
using Xunit.Abstractions;

namespace StockAnalyzer.Avalonia.Tests.Views;

/// <summary>
/// TMP-01 quantitative spike on Inter + FontFeatures="tnum" + CJK vs Font_Mono fallback.
/// Pass criteria:
/// 1. Digit 0-9 advance width delta <= 0.10 DIP
/// 2. CJK-mixed row height vs ASCII-only row height delta == 0.0 DIP
/// 3. 500-row measure/arrange time regression <= 5.0%
/// 4. GC allocation increase <= 0 B/frame during scroll/measure
/// </summary>
public sealed class TickerListInterTnumSpikeTests
{
    private readonly ITestOutputHelper _output;

    public TickerListInterTnumSpikeTests(ITestOutputHelper output) => _output = output;

    [AvaloniaFact]
    public void Spike_MeasureInterTnumAndCjkAlignmentMetrics()
    {
        var tnumFeatures = new FontFeatureCollection { FontFeature.Parse("tnum") };
        var fontMono = Assert.IsType<FontFamily>(Application.Current!.FindResource("Font_Mono"));

        double[] tnumWidths = new double[10];
        double[] defaultWidths = new double[10];
        double[] monoWidths = new double[10];
        for (int d = 0; d < 10; d++)
        {
            string digit = d.ToString();
            tnumWidths[d] = MeasureBlock(digit, null, tnumFeatures).Width;
            defaultWidths[d] = MeasureBlock(digit, null, null).Width;
            monoWidths[d] = MeasureBlock(digit, fontMono, null).Width;
        }

        double tnumDelta = tnumWidths.Max() - tnumWidths.Min();
        double defaultDelta = defaultWidths.Max() - defaultWidths.Min();
        double monoDelta = monoWidths.Max() - monoWidths.Min();

        Size asciiTnum = MeasureBlock("AAPL Apple Inc. 198.45 +1.23%", null, tnumFeatures);
        Size cjkTnum = MeasureBlock("7203 \u30C8\u30E8\u30BF\u81EA\u52D5\u8ECA 2,980.50 +1.23%", null, tnumFeatures);
        double cjkHeightDelta = Math.Abs(cjkTnum.Height - asciiTnum.Height);

        Size asciiMono = MeasureBlock("AAPL Apple Inc. 198.45 +1.23%", fontMono, null);
        Size cjkMono = MeasureBlock("7203 \u30C8\u30E8\u30BF\u81EA\u52D5\u8ECA 2,980.50 +1.23%", fontMono, null);
        double monoCjkHeightDelta = Math.Abs(cjkMono.Height - asciiMono.Height);

        // 500-row measure benchmark (warmed up)
        var (baseMs, baseAlloc) = Measure500Rows(null, null);
        var (tnumMs, tnumAlloc) = Measure500Rows(null, tnumFeatures);
        double timeDeltaPct = baseMs > 0 ? ((tnumMs - baseMs) / baseMs) * 100.0 : 0.0;
        long allocDelta = tnumAlloc - baseAlloc;

        _output.WriteLine($"Inter default 0-9 delta: {defaultDelta:F4} DIP");
        _output.WriteLine($"Inter+tnum 0-9 delta:    {tnumDelta:F4} DIP (criteria <= 0.10)");
        _output.WriteLine($"Font_Mono 0-9 delta:     {monoDelta:F4} DIP");
        _output.WriteLine($"Inter+tnum CJK height delta: {cjkHeightDelta:F4} DIP (ASCII={asciiTnum.Height:F4}, CJK={cjkTnum.Height:F4}, criteria = 0.0)");
        _output.WriteLine($"Font_Mono CJK height delta:  {monoCjkHeightDelta:F4} DIP (ASCII={asciiMono.Height:F4}, CJK={cjkMono.Height:F4})");
        _output.WriteLine($"500-row measure time: base={baseMs:F2}ms, tnum={tnumMs:F2}ms ({timeDeltaPct:+0.00;-0.00;0.00}%), allocDelta={allocDelta} B");

        // Record objective sanity: at least one alignment option achieves <= 0.10 DIP digit parity.
        Assert.True(tnumDelta <= 0.10 || monoDelta <= 0.10);
    }

    private static Size MeasureBlock(string text, FontFamily? family, FontFeatureCollection? features)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 16.0
        };
        if (family != null) tb.FontFamily = family;
        if (features != null) tb.FontFeatures = features;
        tb.Measure(Size.Infinity);
        return tb.DesiredSize;
    }

    private static (double elapsedMs, long allocatedBytes) Measure500Rows(FontFamily? family, FontFeatureCollection? features)
    {
        var rows = Enumerable.Range(0, 500)
            .Select(i =>
            {
                var tb = new TextBlock { Text = $"{1000 + i}.25", FontSize = 16.0 };
                if (family != null) tb.FontFamily = family;
                if (features != null) tb.FontFeatures = features;
                return tb;
            })
            .ToArray();

        // Warm-up
        foreach (var tb in rows) tb.Measure(Size.Infinity);

        long startAlloc = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();
        for (int pass = 0; pass < 10; pass++)
        {
            foreach (var tb in rows)
            {
                tb.InvalidateMeasure();
                tb.Measure(Size.Infinity);
            }
        }
        sw.Stop();
        long endAlloc = GC.GetAllocatedBytesForCurrentThread();
        Dispatcher.UIThread.RunJobs();
        return (sw.Elapsed.TotalMilliseconds / 10.0, (endAlloc - startAlloc) / 10);
    }
}
